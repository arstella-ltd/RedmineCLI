use std::fs::{self, File};
use std::io;
use std::path::{Path, PathBuf};

use crate::api::Client;
use crate::auth;
use crate::cli::AttachmentCommand;
use crate::config::Config;
use crate::context::Context;
use crate::error::{Error, Result};
use crate::models::Attachment;
use crate::output::{self, Clock};

pub fn run(command: AttachmentCommand, ctx: &mut Context) -> Result<i32> {
    let config = Config::load(ctx)?;
    let client = auth::connect(ctx, &config)?;
    match command {
        AttachmentCommand::Download { id, output, force } => {
            let attachment = client.attachment(id)?;
            let existing = if force {
                Existing::Overwrite
            } else {
                Existing::Fail
            };
            let path = download(&client, &attachment, output.as_deref(), existing)?;
            output::success(ctx, &format!("Downloaded to: {}", path.display()))?;
        }
        AttachmentCommand::View { id, image, json } => {
            let attachment = client.attachment(id)?;
            if output::wants_json(json, &config) {
                output::json(ctx, &attachment)?;
            } else {
                let clock = Clock::new(&config, false);
                output::attachment(ctx, &client, &attachment, image, clock)?;
            }
        }
    }
    Ok(0)
}

/// 同名のファイルがある場合の扱い。
#[derive(Clone, Copy)]
pub enum Existing {
    Fail,
    Overwrite,
    /// `name_1.ext` のように番号を付ける。
    Rename,
}

/// 一時ファイルへ受信してから正式な名前にし、途中で切れたファイルを残さない。
pub fn download(
    client: &Client,
    attachment: &Attachment,
    directory: Option<&Path>,
    existing: Existing,
) -> Result<PathBuf> {
    let directory = directory.unwrap_or(Path::new("."));
    fs::create_dir_all(directory).map_err(Error::io(format!(
        "could not create {}",
        directory.display()
    )))?;
    let name = safe_name(&attachment.filename);
    if matches!(existing, Existing::Fail) {
        refuse_existing(&directory.join(&name))?;
    }

    let part = directory.join(format!("{name}.{}.part", std::process::id()));
    let failed = || Error::io(format!("could not download '{name}'"));
    let result = client.download(attachment.id).and_then(|mut reader| {
        let mut file = File::create(&part).map_err(failed())?;
        io::copy(&mut reader, &mut file).map_err(failed())?;
        drop(file);
        let target = match existing {
            Existing::Rename => available_name(directory, &name),
            Existing::Overwrite => directory.join(&name),
            Existing::Fail => {
                let target = directory.join(&name);
                refuse_existing(&target)?;
                target
            }
        };
        fs::rename(&part, &target).map_err(failed())?;
        Ok(target)
    });
    if result.is_err() {
        // 元の失敗を返すことを優先し、残った一時ファイルの削除失敗は無視する。
        let _ = fs::remove_file(&part);
    }
    result
}

fn refuse_existing(path: &Path) -> Result<()> {
    if path.exists() {
        return Err(Error::invalid(format!(
            "file '{}' already exists; use --force to overwrite it",
            path.display()
        )));
    }
    Ok(())
}

fn available_name(directory: &Path, name: &str) -> PathBuf {
    let path = Path::new(name);
    let stem = path.file_stem().unwrap_or_default().to_string_lossy();
    let extension = path
        .extension()
        .map_or(String::new(), |ext| format!(".{}", ext.to_string_lossy()));
    std::iter::once(directory.join(name))
        .chain((1..).map(|n| directory.join(format!("{stem}_{n}{extension}"))))
        .find(|candidate| !candidate.exists())
        .expect("the sequence of candidate names is unbounded")
}

/// サーバーが返したファイル名を、保存先のディレクトリから出ない安全な名前にする。
fn safe_name(filename: &str) -> String {
    let base = filename.rsplit(['/', '\\']).next().unwrap_or_default();
    let kept: String = base
        .chars()
        .filter(|c| !c.is_control() && !matches!(c, '<' | '>' | ':' | '"' | '|' | '?' | '*'))
        .collect();
    // Windows は末尾の点と空白を無視する。`.` と `..` もここで空になる。
    let kept = kept.trim_end_matches(['.', ' ']).trim_start();
    if kept.is_empty() {
        return "attachment".to_owned();
    }
    let stem = kept.split('.').next().unwrap_or_default().to_uppercase();
    let device = matches!(stem.trim_end(), "CON" | "PRN" | "AUX" | "NUL")
        || (stem.len() == 4
            && (stem.starts_with("COM") || stem.starts_with("LPT"))
            && stem.ends_with(|c: char| c.is_ascii_digit()));
    if device {
        format!("_{kept}")
    } else {
        kept.to_owned()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn file_names_cannot_leave_the_directory_or_name_a_device() {
        for (input, expected) in [
            ("報告書.pdf", "報告書.pdf"),
            ("../../etc/passwd", "passwd"),
            ("C:\\temp\\a.txt", "a.txt"),
            ("a:b.txt", "ab.txt"),
            ("..", "attachment"),
            ("", "attachment"),
            ("con.txt", "_con.txt"),
            ("COM1", "_COM1"),
        ] {
            assert_eq!(safe_name(input), expected, "{input}");
        }
    }
}
