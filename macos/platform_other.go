//go:build !unix

package main

import "os"

type fileLock struct{}

func acquireLock(string) (*fileLock, error) { return &fileLock{}, nil }

func (*fileLock) release() {}

func fileOwner(os.FileInfo) (int, bool) { return -1, false }

func redirectOutput(*os.File) {}

func setUmask(mask int) int { return mask }
