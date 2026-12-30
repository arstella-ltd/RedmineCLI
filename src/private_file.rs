//! ファイルの置き換え書き込みと、所有者だけが読めるファイルの作成。

use std::fs::{self, File};
use std::io::{self, Write};
use std::path::Path;

#[derive(Clone, Copy)]
pub enum Access {
    Default,
    /// 作成の時点から本人だけが読み書きできる（Unix は 0600、Windows は専用の ACL）。
    OwnerOnly,
}

/// 同じディレクトリの一時ファイルへ書いてから置き換え、途中で失敗しても元の内容を残す。
pub fn replace(path: &Path, contents: &str, access: Access) -> io::Result<()> {
    // dotfiles 管理などでシンボリックリンクになっている場合は、リンク先を置き換える。
    let target = fs::canonicalize(path).unwrap_or_else(|_| path.to_path_buf());
    let parent = target.parent().ok_or(io::ErrorKind::InvalidInput)?;
    fs::create_dir_all(parent)?;

    let temporary = target.with_extension(format!("{}.tmp", std::process::id()));
    let result = (|| {
        let mut file = match access {
            Access::Default => File::create_new(&temporary)?,
            Access::OwnerOnly => create_owner_only(&temporary)?,
        };
        file.write_all(contents.as_bytes())?;
        file.sync_all()?;
        drop(file);
        fs::rename(&temporary, &target)
    })();
    if result.is_err() {
        // 元の失敗を返すことを優先し、残った一時ファイルの削除失敗は無視する。
        let _ = fs::remove_file(&temporary);
    }
    result
}

/// ファイルを削除する。シンボリックリンクの場合は、内容を持つリンク先を削除する。
pub fn remove(path: &Path) -> io::Result<()> {
    match fs::canonicalize(path).and_then(fs::remove_file) {
        Err(error) if error.kind() == io::ErrorKind::NotFound => Ok(()),
        result => result,
    }
}

#[cfg(unix)]
fn create_owner_only(path: &Path) -> io::Result<File> {
    use std::os::unix::fs::OpenOptionsExt;

    fs::OpenOptions::new()
        .write(true)
        .create_new(true)
        .mode(0o600)
        .open(path)
}

#[cfg(windows)]
fn create_owner_only(path: &Path) -> io::Result<File> {
    use std::os::windows::io::FromRawHandle;
    use std::ptr::null_mut;

    use windows_sys::Win32::Foundation::{GENERIC_WRITE, INVALID_HANDLE_VALUE, LocalFree};
    use windows_sys::Win32::Security::Authorization::{
        ConvertStringSecurityDescriptorToSecurityDescriptorW, SDDL_REVISION_1,
    };
    use windows_sys::Win32::Security::SECURITY_ATTRIBUTES;
    use windows_sys::Win32::Storage::FileSystem::{CREATE_NEW, CreateFileW, FILE_ATTRIBUTE_NORMAL};

    // D:P は親フォルダーからの継承を止める指定で、続く ACE は本人への全権限だけを与える。
    let sddl = wide(format!("D:P(A;;FA;;;{})", current_user_sid()?).as_ref());
    let path = wide(path.as_os_str());
    let mut descriptor = null_mut();
    // SAFETY: 文字列は NUL 終端で、受け取った記述子は CreateFileW の後に一度だけ解放する。
    // 有効なハンドルの所有権は File へ移す。
    unsafe {
        if ConvertStringSecurityDescriptorToSecurityDescriptorW(
            sddl.as_ptr(),
            SDDL_REVISION_1,
            &mut descriptor,
            null_mut(),
        ) == 0
        {
            return Err(io::Error::last_os_error());
        }
        let attributes = SECURITY_ATTRIBUTES {
            nLength: size_of::<SECURITY_ATTRIBUTES>() as u32,
            lpSecurityDescriptor: descriptor,
            bInheritHandle: 0,
        };
        let handle = CreateFileW(
            path.as_ptr(),
            GENERIC_WRITE,
            0,
            &attributes,
            CREATE_NEW,
            FILE_ATTRIBUTE_NORMAL,
            null_mut(),
        );
        let error = io::Error::last_os_error();
        LocalFree(descriptor);
        if handle == INVALID_HANDLE_VALUE {
            return Err(error);
        }
        Ok(File::from_raw_handle(handle))
    }
}

#[cfg(windows)]
fn current_user_sid() -> io::Result<String> {
    use std::ptr::null_mut;

    use windows_sys::Win32::Foundation::{CloseHandle, LocalFree};
    use windows_sys::Win32::Security::Authorization::ConvertSidToStringSidW;
    use windows_sys::Win32::Security::{
        GetTokenInformation, SECURITY_MAX_SID_SIZE, TOKEN_QUERY, TOKEN_USER, TokenUser,
    };
    use windows_sys::Win32::System::Threading::{GetCurrentProcess, OpenProcessToken};

    // TOKEN_USER の後ろに SID 本体が続く。u64 の配列にして構造体の境界に揃える。
    const WORDS: usize = (size_of::<TOKEN_USER>() + SECURITY_MAX_SID_SIZE as usize).div_ceil(8);
    let mut buffer = [0u64; WORDS];
    // SAFETY: buffer は TOKEN_USER と最大長の SID を収める大きさで、GetTokenInformation が
    // 成功した場合だけ読む。トークンと SID 文字列はそれぞれ一度だけ解放する。
    unsafe {
        let mut token = null_mut();
        if OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &mut token) == 0 {
            return Err(io::Error::last_os_error());
        }
        let mut length = 0;
        let read = GetTokenInformation(
            token,
            TokenUser,
            buffer.as_mut_ptr().cast(),
            size_of_val(&buffer) as u32,
            &mut length,
        );
        let error = io::Error::last_os_error();
        CloseHandle(token);
        if read == 0 {
            return Err(error);
        }
        let user = &*buffer.as_ptr().cast::<TOKEN_USER>();
        let mut text = null_mut();
        if ConvertSidToStringSidW(user.User.Sid, &mut text) == 0 {
            return Err(io::Error::last_os_error());
        }
        let length = (0..).take_while(|&index| *text.add(index) != 0).count();
        let sid = String::from_utf16_lossy(std::slice::from_raw_parts(text, length));
        LocalFree(text.cast());
        Ok(sid)
    }
}

#[cfg(windows)]
pub fn wide(text: &std::ffi::OsStr) -> Vec<u16> {
    use std::os::windows::ffi::OsStrExt;

    text.encode_wide().chain([0]).collect()
}
