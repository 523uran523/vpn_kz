// SPDX-License-Identifier: GPL-3.0-or-later

package main

import (
	"context"
	"errors"
	"fmt"
	"os"
	"runtime/debug"
	"sync"
	"time"

	box "github.com/sagernet/sing-box"
	C "github.com/sagernet/sing-box/constant"
	"github.com/sagernet/sing-box/experimental/deprecated"
	"github.com/sagernet/sing-box/include"
	"github.com/sagernet/sing-box/log"
	"github.com/sagernet/sing-box/option"
	singjson "github.com/sagernet/sing/common/json"
	"github.com/sagernet/sing/service"
)

// The VPN core (VLESS Reality, utun, routes, DNS hijack) is sing-box built
// into this binary as a Go library, the way android/native/kz.go embeds it.
// No separate sing-box install or process is needed.
//
// Build tags: with_utls (Reality needs uTLS) and with_gvisor (the default
// "mixed" tun stack); see the Makefile.

type engine interface {
	Name() string
	Check(config []byte) error
	Start(config []byte) (engineSession, error)
}

type engineSession interface {
	// Stop closes the tunnel; sing-box removes its routes.
	Stop() error
	// Done delivers an error if the core stops on its own; nil never fires.
	Done() <-chan error
}

func init() {
	if C.Version == "unknown" {
		C.Version = coreVersion()
	}
}

// coreVersion reads the sing-box module version this binary was built with.
func coreVersion() string {
	if info, ok := debug.ReadBuildInfo(); ok {
		for _, dep := range info.Deps {
			if dep.Path == "github.com/sagernet/sing-box" {
				if dep.Replace != nil {
					dep = dep.Replace
				}
				if len(dep.Version) > 1 && dep.Version[0] == 'v' {
					return dep.Version[1:]
				}
				return dep.Version
			}
		}
	}
	return "unknown"
}

type embeddedEngine struct{}

func (embeddedEngine) Name() string { return "sing-box " + C.Version + " (built in)" }

// Mirrors cmd/sing-box: deprecation warnings to stderr, then the registry of
// inbound/outbound/DNS types.
func coreContext() context.Context {
	ctx := service.ContextWith(context.Background(), deprecated.NewStderrManager(log.StdLogger()))
	return include.Context(ctx)
}

func coreOptions(ctx context.Context, config []byte) (option.Options, error) {
	options, err := singjson.UnmarshalExtendedContext[option.Options](ctx, config)
	if err != nil {
		return option.Options{}, fmt.Errorf("decode config: %w", err)
	}
	return options, nil
}

// Check is `sing-box check`: build every component, start nothing.
func (embeddedEngine) Check(config []byte) error {
	ctx := coreContext()
	options, err := coreOptions(ctx, config)
	if err != nil {
		return err
	}
	ctx, cancel := context.WithCancel(service.ExtendContext(ctx))
	defer cancel()
	instance, err := box.New(box.Options{Context: ctx, Options: options})
	if err != nil {
		return fmt.Errorf("create service: %w", err)
	}
	return instance.Close()
}

// Start returns once the utun is up and the routes are set.
func (embeddedEngine) Start(config []byte) (engineSession, error) {
	ctx := coreContext()
	options, err := coreOptions(ctx, config)
	if err != nil {
		return nil, err
	}
	ctx, cancel := context.WithCancel(service.ExtendContext(ctx))
	instance, err := box.New(box.Options{Context: ctx, Options: options})
	if err != nil {
		cancel()
		return nil, fmt.Errorf("create service: %w", err)
	}
	if err := instance.Start(); err != nil {
		_ = instance.Close()
		cancel()
		return nil, fmt.Errorf("start service: %w", err)
	}
	return &embeddedSession{instance: instance, cancel: cancel}, nil
}

type embeddedSession struct {
	instance *box.Box
	cancel   context.CancelFunc
	once     sync.Once
	err      error
}

func (s *embeddedSession) Stop() error {
	s.once.Do(func() {
		s.err = s.instance.Close()
		s.cancel()
	})
	return s.err
}

func (s *embeddedSession) Done() <-chan error { return nil }

// stopEngine waits up to 10 s or until a second signal. If the core hangs,
// the process exits anyway and the kernel removes the utun with its routes.
func stopEngine(session engineSession, signals <-chan os.Signal) error {
	done := make(chan error, 1)
	go func() { done <- session.Stop() }()
	timer := time.NewTimer(10 * time.Second)
	defer timer.Stop()
	select {
	case err := <-done:
		return err
	case <-signals:
		return errors.New("stop interrupted")
	case <-timer.C:
		return errors.New("the core did not stop in 10 s")
	}
}
