//go:build !windows

package config

import (
	"os"
	"path/filepath"
	"testing"
)

func TestCredentialsAreReadableOnlyByOwner(t *testing.T) {
	s := Store{Dir: t.TempDir()}
	if err := s.SetCredential("default", "secret"); err != nil {
		t.Fatal(err)
	}
	info, err := os.Stat(filepath.Join(s.Dir, credentialsFile))
	if err != nil || info.Mode().Perm() != 0o600 {
		t.Errorf("mode = %v, %v", info.Mode(), err)
	}
}
