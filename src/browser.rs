use std::process::Command;

use url::Url;

use crate::context::Context;
use crate::error::{Error, Result};

/// 既定のブラウザー、または `BROWSER` で指定されたコマンドで URL を開く。
pub fn open(ctx: &mut Context, what: &str, url: &Url) -> Result<i32> {
    let disabled = ctx
        .var("REDMINE_CLI_DISABLE_BROWSER")
        .is_some_and(|value| value == "1" || value.eq_ignore_ascii_case("true"));
    if disabled {
        writeln!(ctx.out, "Browser opening disabled. URL: {url}")?;
        return Ok(0);
    }
    command(ctx.var("BROWSER"), url.as_str())
        .spawn()
        .map_err(Error::io(format!(
            "could not open a browser; open {url} manually"
        )))?;
    writeln!(ctx.out, "Opening {what} in browser: {url}")?;
    Ok(0)
}

fn command(browser: Option<String>, url: &str) -> Command {
    // `%s` を含む指定は引数付きのコマンド、含まない指定は空白も含めて実行ファイルのパスとみなす。
    if let Some(browser) = browser {
        let mut words = browser.split_whitespace();
        return match words.next() {
            Some(program) if browser.contains("%s") => {
                let mut command = Command::new(program);
                command.args(words.map(|word| word.replace("%s", url)));
                command
            }
            _ => {
                let mut command = Command::new(&browser);
                command.arg(url);
                command
            }
        };
    }
    if cfg!(windows) {
        // cmd の start と違い、URL の & などをシェルが解釈しない。
        let mut command = Command::new("rundll32");
        command.args(["url.dll,FileProtocolHandler", url]);
        command
    } else {
        let mut command = Command::new(if cfg!(target_os = "macos") {
            "open"
        } else {
            "xdg-open"
        });
        command.arg(url);
        command
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn browser_variable_is_a_program_or_a_template() {
        let template = command(Some("ff --new-tab %s".into()), "https://r/?a=1&b=2");
        assert_eq!(template.get_program(), "ff");
        assert_eq!(
            template.get_args().collect::<Vec<_>>(),
            ["--new-tab", "https://r/?a=1&b=2"]
        );
        let program = command(Some("C:\\Program Files\\b.exe".into()), "https://r/");
        assert_eq!(program.get_program(), "C:\\Program Files\\b.exe");
    }
}
