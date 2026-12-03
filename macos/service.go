package main

import (
	"bufio"
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net"
	"net/netip"
	"os"
	"os/signal"
	"os/user"
	"path/filepath"
	"runtime"
	"strconv"
	"sync"
	"syscall"
	"time"
)

// The service is this same binary started by launchd as root
// (-service -owner-uid N). The menu bar app, running as the user, talks to
// it over a unix socket that only the owner (and root) may use, so connecting
// needs no password after the one-time install.

var (
	socketPath     = "/var/run/kzvpn.sock"
	serviceLogPath = "/Library/Logs/KZVPN/service.log"
)

const (
	serviceLabel   = "local.kzvpn.service"
	requestLimit   = 4096
	logTailBytes   = 64 << 10
	logRotateBytes = 5 << 20
)

type serviceRequest struct {
	Cmd string `json:"cmd"`
}

type serviceStatus struct {
	State    string   `json:"state"` // disconnected, connecting, connected, disconnecting
	Since    int64    `json:"since,omitempty"`
	Endpoint string   `json:"endpoint,omitempty"`
	DNS      []string `json:"dns,omitempty"`
	Message  string   `json:"message,omitempty"`
	Profile  bool     `json:"profile"`
	Version  string   `json:"version"`
}

type serviceResponse struct {
	OK     bool           `json:"ok"`
	Error  string         `json:"error,omitempty"`
	Status *serviceStatus `json:"status,omitempty"`
	Logs   string         `json:"logs,omitempty"`
}

type kzService struct {
	core        engine
	ownerUID    int
	profilePath string
	dns         systemDNS
	tunUp       func(netip.Addr) bool
	logPath     string
	out         io.Writer

	op sync.Mutex // serializes connect and disconnect
	mu sync.Mutex // guards the fields below
	// state is one of the serviceStatus states.
	state    string
	tunnel   *tunnel
	endpoint string
	message  string
}

func (s *kzService) logf(format string, args ...any) {
	fmt.Fprintf(s.out, "%s %s\n", time.Now().Format("2006-01-02 15:04:05"), fmt.Sprintf(format, args...))
}

func (s *kzService) warnf(format string, args ...any) {
	text := fmt.Sprintf(format, args...)
	s.logf("warning: %s", text)
	s.mu.Lock()
	s.message = text
	s.mu.Unlock()
}

// readProfile refuses files another user could have written: root must not
// act on a profile the owner did not control.
func (s *kzService) readProfile() ([]byte, error) {
	file, err := os.OpenFile(s.profilePath, os.O_RDONLY|syscall.O_NOFOLLOW, 0)
	if errors.Is(err, os.ErrNotExist) {
		return nil, errors.New("no profile yet: activate a key first")
	}
	if err != nil {
		return nil, fmt.Errorf("profile: %w", err)
	}
	defer file.Close()
	info, err := file.Stat()
	if err != nil {
		return nil, err
	}
	if !info.Mode().IsRegular() || info.Size() > 1<<20 {
		return nil, errors.New("profile is not a regular file")
	}
	if uid, ok := fileOwner(info); !ok || (uid != s.ownerUID && uid != 0) {
		return nil, errors.New("profile belongs to another user")
	}
	if info.Mode().Perm()&0o022 != 0 {
		return nil, fmt.Errorf("profile is writable by other users; run: chmod 600 %q", s.profilePath)
	}
	return io.ReadAll(file)
}

func (s *kzService) open() (*tunnel, string, error) {
	raw, err := s.readProfile()
	if err != nil {
		return nil, "", err
	}
	params, err := extractParams(raw)
	if err != nil {
		return nil, "", err
	}
	prepared, info, err := prepareProfile(buildConfig(params))
	if err != nil {
		return nil, "", err
	}
	s.logf("connecting to %s", info.Endpoint)
	t, err := openTunnel(s.core, prepared, info, tunnelOptions{dns: s.dns, tunUp: s.tunUp, logf: s.logf, warnf: s.warnf})
	return t, net.JoinHostPort(params.Server, strconv.Itoa(params.Port)), err
}

func (s *kzService) connect() error {
	s.op.Lock()
	defer s.op.Unlock()
	s.mu.Lock()
	if s.tunnel != nil {
		s.mu.Unlock()
		return nil
	}
	s.state, s.message = "connecting", ""
	s.mu.Unlock()

	t, endpoint, err := s.open()

	s.mu.Lock()
	defer s.mu.Unlock()
	if err != nil {
		s.state, s.message = "disconnected", err.Error()
		s.logf("connect failed: %v", err)
		return err
	}
	s.tunnel, s.state, s.endpoint = t, "connected", endpoint
	s.logf("connected")
	if done := t.session.Done(); done != nil {
		go func() {
			err := <-done
			s.disconnectTunnel(t, fmt.Sprintf("the core stopped: %v", err))
		}()
	}
	return nil
}

func (s *kzService) disconnect(reason string) error {
	s.mu.Lock()
	t := s.tunnel
	s.mu.Unlock()
	if t == nil {
		return nil
	}
	return s.disconnectTunnel(t, reason)
}

func (s *kzService) disconnectTunnel(t *tunnel, reason string) error {
	s.op.Lock()
	defer s.op.Unlock()
	s.mu.Lock()
	if s.tunnel != t {
		s.mu.Unlock()
		return nil // already closed
	}
	s.state = "disconnecting"
	s.mu.Unlock()

	err := t.close(nil)

	s.mu.Lock()
	s.tunnel, s.state, s.endpoint = nil, "disconnected", ""
	s.message = reason
	if err != nil {
		s.message = err.Error()
	}
	s.mu.Unlock()
	s.logf("disconnected %s", reason)
	return err
}

func (s *kzService) status() serviceStatus {
	s.mu.Lock()
	defer s.mu.Unlock()
	status := serviceStatus{State: s.state, Endpoint: s.endpoint, Message: s.message, Version: appVersion}
	if s.tunnel != nil {
		status.Since = s.tunnel.started.Unix()
		status.DNS = s.tunnel.changed
	}
	_, err := os.Stat(s.profilePath)
	status.Profile = err == nil
	return status
}

func (s *kzService) handle(request serviceRequest) serviceResponse {
	var err error
	switch request.Cmd {
	case "status":
	case "connect":
		err = s.connect()
	case "disconnect":
		err = s.disconnect("")
	case "logs":
		return serviceResponse{OK: true, Logs: tailFile(s.logPath, logTailBytes)}
	default:
		return serviceResponse{Error: "unknown command"}
	}
	status := s.status()
	response := serviceResponse{OK: err == nil, Status: &status}
	if err != nil {
		response.Error = err.Error()
	}
	return response
}

func (s *kzService) serve(listener *net.UnixListener) error {
	for {
		conn, err := listener.AcceptUnix()
		if err != nil {
			if errors.Is(err, net.ErrClosed) {
				return nil
			}
			time.Sleep(100 * time.Millisecond)
			continue
		}
		go s.serveConn(conn)
	}
}

func (s *kzService) serveConn(conn *net.UnixConn) {
	defer conn.Close()
	_ = conn.SetDeadline(time.Now().Add(2 * time.Minute))
	reply := func(response serviceResponse) {
		data, _ := json.Marshal(response)
		_, _ = conn.Write(append(data, '\n'))
	}
	if uid, err := peerUID(conn); err != nil || (uid != s.ownerUID && uid != 0) {
		reply(serviceResponse{Error: "not allowed"})
		return
	}
	line, err := bufio.NewReader(io.LimitReader(conn, requestLimit)).ReadBytes('\n')
	if err != nil && !errors.Is(err, io.EOF) {
		return
	}
	var request serviceRequest
	if err := json.Unmarshal(line, &request); err != nil {
		reply(serviceResponse{Error: "bad request"})
		return
	}
	reply(s.handle(request))
}

// recoverDNS undoes a DNS switch left by a crashed session, unless a console
// session is running right now and owns it.
func (s *kzService) recoverDNS() {
	if err := ensurePrivateDir(stateDir); err != nil {
		return
	}
	lock, err := acquireLock(filepath.Join(stateDir, "lock"))
	if err != nil {
		return
	}
	defer lock.release()
	if restored, err := s.dns.restore(); err != nil {
		s.logf("warning: DNS left by an interrupted session not restored: %v", err)
	} else if restored {
		s.logf("restored the system DNS left by an interrupted session")
	}
}

func listenSocket(path string, ownerUID int) (*net.UnixListener, error) {
	if conn, err := net.DialTimeout("unix", path, time.Second); err == nil {
		conn.Close()
		return nil, errors.New("another service instance is already listening")
	}
	_ = os.Remove(path)
	old := setUmask(0o177) // the socket exists 0600 from the start
	listener, err := net.ListenUnix("unix", &net.UnixAddr{Name: path, Net: "unix"})
	setUmask(old)
	if err != nil {
		return nil, err
	}
	listener.SetUnlinkOnClose(true)
	if err := os.Chown(path, ownerUID, -1); err != nil {
		listener.Close()
		return nil, err
	}
	if err := os.Chmod(path, 0o600); err != nil {
		listener.Close()
		return nil, err
	}
	return listener, nil
}

// openServiceLog keeps the journal root-only (0600): the app reads it through
// the socket, so other local users cannot.
func openServiceLog(path string) (*os.File, error) {
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		return nil, err
	}
	if info, err := os.Stat(path); err == nil && info.Size() > logRotateBytes {
		_ = os.Rename(path, path+".1")
	}
	file, err := os.OpenFile(path, os.O_CREATE|os.O_WRONLY|os.O_APPEND, 0o600)
	if err != nil {
		return nil, err
	}
	_ = file.Chmod(0o600)
	return file, nil
}

func tailFile(path string, limit int64) string {
	file, err := os.Open(path)
	if err != nil {
		return ""
	}
	defer file.Close()
	info, err := file.Stat()
	if err != nil {
		return ""
	}
	start := info.Size() - limit
	if start < 0 {
		start = 0
	}
	data, err := io.ReadAll(io.NewSectionReader(file, start, info.Size()-start))
	if err != nil {
		return ""
	}
	if start > 0 {
		if i := bytes.IndexByte(data, '\n'); i >= 0 {
			data = data[i+1:]
		}
	}
	return string(data)
}

func ownerHome(uid int) (string, error) {
	if uid <= 0 {
		return "", errors.New("owner uid must be a regular user")
	}
	account, err := user.LookupId(strconv.Itoa(uid))
	if err != nil {
		return "", fmt.Errorf("user %d: %w", uid, err)
	}
	return account.HomeDir, nil
}

func cmdService(ownerUID int) int {
	if runtime.GOOS != "darwin" {
		return errorf("the service runs on macOS")
	}
	if os.Geteuid() != 0 {
		return errorf("the service runs as root (launchd); install it with -install-service")
	}
	home, err := ownerHome(ownerUID)
	if err != nil {
		return errorf("%v", err)
	}
	logFile, err := openServiceLog(serviceLogPath)
	if err == nil {
		redirectOutput(logFile) // sing-box writes its own log to stdout/stderr
	}
	s := &kzService{
		core:        embeddedEngine{},
		ownerUID:    ownerUID,
		profilePath: filepath.Join(home, "Library", "Application Support", "KZVPN", "config.json"),
		dns:         systemDNS{run: execRunner{}, backupPath: dnsBackupPath()},
		tunUp:       interfaceHas,
		logPath:     serviceLogPath,
		out:         os.Stdout,
		state:       "disconnected",
	}
	s.logf("service %s started, %s, owner uid %d", appVersion, embeddedEngine{}.Name(), ownerUID)
	s.recoverDNS()
	listener, err := listenSocket(socketPath, ownerUID)
	if err != nil {
		s.logf("error: %v", err)
		return 1
	}
	signal.Ignore(syscall.SIGHUP)
	signals := make(chan os.Signal, 1)
	signal.Notify(signals, syscall.SIGTERM, os.Interrupt)
	go func() {
		sig := <-signals
		s.logf("%v received, stopping", sig)
		_ = s.disconnect("the service stopped")
		listener.Close()
	}()
	_ = s.serve(listener)
	s.logf("service stopped")
	return 0
}

// callService sends one command to the service.
func callService(cmd string, timeout time.Duration) (serviceResponse, error) {
	conn, err := net.DialTimeout("unix", socketPath, 3*time.Second)
	if err != nil {
		return serviceResponse{}, fmt.Errorf("the service is not running (%v)", err)
	}
	defer conn.Close()
	_ = conn.SetDeadline(time.Now().Add(timeout))
	data, _ := json.Marshal(serviceRequest{Cmd: cmd})
	if _, err := conn.Write(append(data, '\n')); err != nil {
		return serviceResponse{}, err
	}
	line, err := bufio.NewReader(io.LimitReader(conn, 1<<20)).ReadBytes('\n')
	if err != nil && !errors.Is(err, io.EOF) {
		return serviceResponse{}, err
	}
	var response serviceResponse
	if err := json.Unmarshal(line, &response); err != nil {
		return serviceResponse{}, fmt.Errorf("bad answer from the service: %w", err)
	}
	return response, nil
}

func cmdCtl(cmd string) int {
	response, err := callService(cmd, 2*time.Minute)
	if err != nil {
		return errorf("%v", err)
	}
	if cmd == "logs" {
		fmt.Print(response.Logs)
		return 0
	}
	if st := response.Status; st != nil {
		fmt.Printf("state: %s\nservice: %s\nprofile: %v\n", st.State, st.Version, st.Profile)
		if st.Endpoint != "" {
			fmt.Printf("endpoint: %s\n", st.Endpoint)
		}
		if st.Since > 0 {
			fmt.Printf("since: %s\n", time.Unix(st.Since, 0).Format("15:04:05"))
		}
		if len(st.DNS) > 0 {
			fmt.Printf("dns via tunnel: %v\n", st.DNS)
		}
		if st.Message != "" {
			fmt.Printf("message: %s\n", st.Message)
		}
	}
	if !response.OK {
		return errorf("%s", response.Error)
	}
	return 0
}
