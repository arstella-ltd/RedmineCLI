//! 拡張コマンドの例。`redmine-example` を PATH に置くと `redmine example <引数>` で起動する。
//! 受け取った引数と環境変数を表示し、`fail` を渡すと終了コード 3 を返す。

use std::process::ExitCode;

fn main() -> ExitCode {
    let args: Vec<String> = std::env::args().skip(1).collect();
    println!("args={args:?}");
    for name in [
        "REDMINE_URL",
        "REDMINE_USER",
        "REDMINE_PROJECT",
        "REDMINE_TIME_FORMAT",
        "REDMINE_OUTPUT_FORMAT",
        "REDMINE_CONFIG_DIR",
    ] {
        println!("{name}={}", std::env::var(name).unwrap_or_default());
    }
    // API キーは画面に出さず、受け取れたかどうかだけを示す。
    let key = std::env::var("REDMINE_API_KEY").unwrap_or_default();
    println!("REDMINE_API_KEY length={}", key.len());

    if args.iter().any(|arg| arg == "fail") {
        ExitCode::from(3)
    } else {
        ExitCode::SUCCESS
    }
}
