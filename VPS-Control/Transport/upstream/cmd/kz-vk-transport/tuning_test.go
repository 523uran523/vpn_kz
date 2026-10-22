package main

import (
	"bytes"
	"context"
	"os"
	"testing"
)

func TestTuningOffline(t *testing.T) {
	path := writeTestJSON(t, validConfig())
	before, _ := os.ReadFile(path)
	for _, opt := range [][]string{
		{"-connections", "0", "-transport", "tcp"},
		{"-connections", "4", "-transport", "udp"},
		{"-connections", "10"},
	} {
		var output bytes.Buffer
		args := append([]string{"check", "-config", path}, opt...)
		if execute(context.Background(), args, &output, func(config) packetTransport { t.Fatal("offline started transport"); return nil }) != 0 {
			t.Fatal(output.String())
		}
	}
	for _, opt := range [][]string{{"-connections", "11"}, {"-connections", "-1"}, {"-transport", "auto"}, {"-transport", "PRIVATE"}} {
		var output bytes.Buffer
		if execute(context.Background(), append([]string{"check", "-config", path}, opt...), &output, func(config) packetTransport { t.Fatal("invalid started"); return nil }) != 2 {
			t.Fatal("accepted invalid tuning")
		}
		if bytes.Contains(output.Bytes(), []byte("PRIVATE")) {
			t.Fatal("raw options leaked")
		}
	}
	after, _ := os.ReadFile(path)
	if !bytes.Equal(before, after) {
		t.Fatal("private profile rewritten")
	}
	c := validConfig()
	c.UseUDP = true
	c.NumConns = 4
	pc := transportConfig(c)
	if !pc.UseUDP || pc.NumConns != 4 || !pc.UseSrtp || !pc.DisableAutoCaptcha {
		t.Fatal("tuning mapping changed safety")
	}
}
