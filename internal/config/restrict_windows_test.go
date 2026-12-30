package config

import (
	"path/filepath"
	"strings"
	"testing"

	"golang.org/x/sys/windows"
)

func TestCredentialsAreReadableOnlyByOwner(t *testing.T) {
	s := Store{Dir: t.TempDir()}
	if err := s.SetCredential("default", "secret"); err != nil {
		t.Fatal(err)
	}
	sd, err := windows.GetNamedSecurityInfo(filepath.Join(s.Dir, credentialsFile),
		windows.SE_FILE_OBJECT, windows.DACL_SECURITY_INFORMATION)
	if err != nil {
		t.Fatal(err)
	}
	user, err := windows.GetCurrentProcessToken().GetTokenUser()
	if err != nil {
		t.Fatal(err)
	}
	// D:P は継承なし。許可する項目は 1 つで、現在のユーザーを指す。
	sddl := sd.String()
	if !strings.HasPrefix(sddl, "D:P") || strings.Count(sddl, "(") != 1 || !strings.Contains(sddl, user.User.Sid.String()) {
		t.Errorf("DACL = %s", sddl)
	}
}
