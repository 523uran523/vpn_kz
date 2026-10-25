package proxy

import (
	"errors"
	"io"
	"net"
	"time"
)

func (s *srtpSessionConn) Write(b []byte) (int, error) {
	if s.writeBudget <= 0 {
		return s.Conn.Write(b)
	}
	s.writeMu.Lock()
	defer s.writeMu.Unlock()
	s.deadlineMu.Lock()
	if s.closing || s.writeFailed {
		s.deadlineMu.Unlock()
		return 0, net.ErrClosed
	}
	err := s.ctlConn.SetWriteDeadline(time.Now().Add(s.writeBudget))
	s.deadlineMu.Unlock()
	if err != nil {
		return 0, err
	}
	n, err := s.Conn.Write(b)
	if err == nil && n != len(b) {
		err = io.ErrShortWrite
	}
	s.deadlineMu.Lock()
	if err != nil {
		s.writeFailed = true
		var timeout net.Error
		if errors.As(err, &timeout) && timeout.Timeout() && s.writeStalls != nil {
			s.writeStalls.Add(1)
		}
	}
	if !s.closing {
		d := time.Time{}
		if s.writeFailed {
			d = time.Now()
		}
		if resetErr := s.ctlConn.SetWriteDeadline(d); resetErr != nil && err == nil {
			s.writeFailed = true
			err = resetErr
		}
	}
	s.deadlineMu.Unlock()
	return n, err
}
