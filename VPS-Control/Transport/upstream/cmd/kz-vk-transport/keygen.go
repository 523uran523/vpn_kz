// SPDX-License-Identifier: GPL-3.0-or-later
package main

import (
	"crypto/ecdh"
	"crypto/rand"
	"encoding/base64"
	"encoding/json"
	"errors"
	"flag"
	"io"
	"os"
)

type keyFile struct {
	PrivateKey string `json:"private_key"`
	PublicKey  string `json:"public_key"`
}

func generateKeyFile(path string) (string, error) {
	if !localAbsolutePath(path) {
		return "", errors.New("absolute local output path required")
	}
	key, err := ecdh.X25519().GenerateKey(rand.Reader)
	if err != nil {
		return "", errors.New("key generation failed")
	}
	// Store the conventional WireGuard clamped private-key representation.
	privateBytes := key.Bytes()
	privateBytes[0] &= 248
	privateBytes[31] = (privateBytes[31] & 127) | 64
	key, err = ecdh.X25519().NewPrivateKey(privateBytes)
	if err != nil {
		return "", errors.New("key preparation failed")
	}
	public := base64.StdEncoding.EncodeToString(key.PublicKey().Bytes())
	data, err := json.Marshal(keyFile{PrivateKey: base64.StdEncoding.EncodeToString(key.Bytes()), PublicKey: public})
	if err != nil {
		return "", errors.New("key encoding failed")
	}
	// Windows requires the containing directory's ACL to be private beforehand;
	// Go's mode 0600 alone is not a Windows ACL. Never overwrite an existing key.
	f, err := os.OpenFile(path, os.O_WRONLY|os.O_CREATE|os.O_EXCL, 0600)
	if err != nil {
		return "", errors.New("new key file could not be created")
	}
	_, writeErr := f.Write(append(data, '\n'))
	if writeErr == nil {
		writeErr = f.Sync()
	}
	closeErr := f.Close()
	if writeErr != nil || closeErr != nil {
		return "", errors.New("key file write failed; inspect the new output file locally")
	}
	return public, nil
}

func keygenCommand(args []string, emit func(event)) int {
	fs := flag.NewFlagSet("keygen", flag.ContinueOnError)
	fs.SetOutput(io.Discard)
	path := fs.String("out", "", "new absolute private output file")
	if fs.Parse(args) != nil || fs.NArg() != 0 {
		emit(event{State: "error", Code: "invalid_arguments"})
		return 2
	}
	public, err := generateKeyFile(*path)
	if err != nil {
		emit(event{State: "error", Code: "keygen_failed", Message: err.Error()})
		return 2
	}
	emit(event{State: "key_created", PublicKey: public})
	return 0
}
