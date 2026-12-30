use crate::error::{Error, Result};

const SERVICE: &str = "redmine-cli";

/// API キーの安全な保存先。失敗は呼び出し元へ返し、平文の保存へは切り替えない。
pub trait SecretStore {
    fn get(&self, account: &str) -> Result<Option<String>>;
    fn set(&self, account: &str, secret: &str) -> Result<()>;
    /// 削除した項目があれば `true` を返す。
    fn delete(&self, account: &str) -> Result<bool>;
}

pub struct OsKeyring;

#[cfg(not(windows))]
impl SecretStore for OsKeyring {
    fn get(&self, account: &str) -> Result<Option<String>> {
        match entry(account)?.get_password() {
            Ok(secret) => Ok(Some(secret)),
            Err(keyring::Error::NoEntry) => Ok(None),
            Err(error) => Err(Error::Keyring(error.into())),
        }
    }

    fn set(&self, account: &str, secret: &str) -> Result<()> {
        entry(account)?
            .set_password(secret)
            .map_err(|error| Error::Keyring(error.into()))
    }

    fn delete(&self, account: &str) -> Result<bool> {
        match entry(account)?.delete_credential() {
            Ok(()) => Ok(true),
            Err(keyring::Error::NoEntry) => Ok(false),
            Err(error) => Err(Error::Keyring(error.into())),
        }
    }
}

#[cfg(not(windows))]
fn entry(account: &str) -> Result<keyring::Entry> {
    keyring::Entry::new(SERVICE, account).map_err(|error| Error::Keyring(error.into()))
}

#[cfg(windows)]
impl SecretStore for OsKeyring {
    fn get(&self, account: &str) -> Result<Option<String>> {
        windows::read(account).map_err(|error| Error::Keyring(error.into()))
    }

    fn set(&self, account: &str, secret: &str) -> Result<()> {
        windows::write(account, secret).map_err(|error| Error::Keyring(error.into()))
    }

    fn delete(&self, account: &str) -> Result<bool> {
        windows::delete(account).map_err(|error| Error::Keyring(error.into()))
    }
}

/// 資格情報マネージャーの汎用資格情報。C#、Go、Blood 版と同じ項目を読み書きできるよう、
/// 項目名と文字コードをそろえる。`keyring` クレートの既定の形式は、どちらも異なる。
#[cfg(windows)]
mod windows {
    use std::io;
    use std::ptr::{null_mut, slice_from_raw_parts};

    use windows_sys::Win32::Foundation::ERROR_NOT_FOUND;
    use windows_sys::Win32::Security::Credentials::{
        CRED_PERSIST_LOCAL_MACHINE, CRED_TYPE_GENERIC, CREDENTIALW, CredDeleteW, CredFree,
        CredReadW, CredWriteW,
    };

    use super::SERVICE;
    use crate::private_file::wide;

    pub fn read(account: &str) -> io::Result<Option<String>> {
        let target = wide(target_name(account).as_ref());
        let mut credential: *mut CREDENTIALW = null_mut();
        // SAFETY: target は NUL 終端。成功時に受け取る領域は、内容を複写してから一度だけ解放する。
        let blob = unsafe {
            if CredReadW(target.as_ptr(), CRED_TYPE_GENERIC, 0, &mut credential) == 0 {
                return absent_or_error().map(|()| None);
            }
            let size = (*credential).CredentialBlobSize as usize;
            let blob = match size {
                // 値が空の項目では、ポインターが NULL のことがある。
                0 => Vec::new(),
                _ => (*slice_from_raw_parts((*credential).CredentialBlob, size)).to_vec(),
            };
            CredFree(credential.cast());
            blob
        };
        decode(blob).map(Some)
    }

    pub fn write(account: &str, secret: &str) -> io::Result<()> {
        let mut target = wide(target_name(account).as_ref());
        let mut user = wide(account.as_ref());
        let mut blob = secret.as_bytes().to_vec();
        let credential = CREDENTIALW {
            Type: CRED_TYPE_GENERIC,
            TargetName: target.as_mut_ptr(),
            UserName: user.as_mut_ptr(),
            CredentialBlobSize: u32::try_from(blob.len()).map_err(io::Error::other)?,
            CredentialBlob: blob.as_mut_ptr(),
            Persist: CRED_PERSIST_LOCAL_MACHINE,
            ..Default::default()
        };
        // SAFETY: credential が指す領域は呼び出しの間有効で、文字列は NUL 終端。
        match unsafe { CredWriteW(&credential, 0) } {
            0 => Err(io::Error::last_os_error()),
            _ => Ok(()),
        }
    }

    /// 削除した項目があれば `true` を返す。
    pub fn delete(account: &str) -> io::Result<bool> {
        let target = wide(target_name(account).as_ref());
        // SAFETY: target は NUL 終端。
        match unsafe { CredDeleteW(target.as_ptr(), CRED_TYPE_GENERIC, 0) } {
            0 => absent_or_error().map(|()| false),
            _ => Ok(true),
        }
    }

    /// 直前の失敗が「項目がない」ことによるものなら `Ok` を返す。
    fn absent_or_error() -> io::Result<()> {
        let error = io::Error::last_os_error();
        match error.raw_os_error() {
            Some(code) if code == ERROR_NOT_FOUND as i32 => Ok(()),
            _ => Err(error),
        }
    }

    fn target_name(account: &str) -> String {
        format!("{SERVICE}:{account}")
    }

    fn decode(blob: Vec<u8>) -> io::Result<String> {
        // 元のエラーは値のバイト列を持つため、引き継がない。
        String::from_utf8(blob).map_err(|_| {
            io::Error::new(
                io::ErrorKind::InvalidData,
                "the stored API key is not valid UTF-8",
            )
        })
    }

    #[cfg(test)]
    mod tests {
        use super::*;

        #[test]
        fn the_target_name_and_encoding_match_the_other_implementations() {
            assert_eq!(
                target_name("https://r.example/redmine|work"),
                "redmine-cli:https://r.example/redmine|work"
            );
            assert_eq!(decode(b"0123abcd".to_vec()).unwrap(), "0123abcd");
            assert_eq!(decode("鍵".as_bytes().to_vec()).unwrap(), "鍵");

            let error = decode(vec![b'k', 0xff]).unwrap_err();
            assert_eq!(error.kind(), io::ErrorKind::InvalidData);
        }
    }
}
