use std::io::{self, Write};

use clap::{Arg, Command, CommandFactory};

use crate::cli::Cli;
use crate::context::Context;
use crate::error::Result;

const GUIDE: &str = r#"# RedmineCLI - Command Reference for LLMs

RedmineCLI (`redmine`) manages Redmine tickets from the command line, with a GitHub CLI-like interface.

## Authentication

```bash
redmine auth login --url https://redmine.example.com                    # asks for the API key
redmine auth login --url https://redmine.example.com --with-token < key  # non-interactive
redmine auth status
```

- `REDMINE_API_KEY` takes precedence over the stored API key. Set `REDMINE_URL` with it to work without a profile.
- API keys are stored in the OS keyring. `--insecure-storage` stores them in `credentials.yml` in plain text instead.
- `REDMINE_CONFIG_DIR` overrides the config directory (Windows: `%APPDATA%\redmine`, macOS/Linux: `~/.config/redmine`).

## Common workflows

```bash
redmine issue list --assignee @me --status open --json
redmine issue list --search "login error" --project my-project
redmine issue view 123 --comments --json
redmine issue create --project my-project --subject "Fix login" --assignee @me
redmine issue edit 123 --status "In Progress" --done-ratio 50 --notes "Started"
redmine issue edit 123 --assignee ""            # clears the assignee
redmine issue comment 123 -m "Fixed in abc123"
redmine issue close 123 124 -m "Released"
redmine issue attachment download 123 --all -o ./files
```

## Conventions

- `--json` prints machine-readable output to stdout. Errors and warnings go to stderr.
- Exit codes: 0 on success, 1 on failure, 2 on invalid arguments.
- Names are matched case-insensitively. IDs work wherever a name does.
- `redmine <name>` runs the external extension `redmine-<name>`.

## All commands and options
"#;

pub fn run(ctx: &mut Context) -> Result<i32> {
    write!(ctx.out, "{GUIDE}")?;
    let root = Cli::command();
    describe(&mut ctx.out, &root, "redmine")?;
    Ok(0)
}

fn describe(out: &mut dyn Write, command: &Command, path: &str) -> io::Result<()> {
    let arguments: Vec<&Arg> = command.get_arguments().collect();
    if !arguments.is_empty() || !command.has_subcommands() {
        writeln!(out, "\n### `{path}`\n")?;
        if let Some(about) = command.get_about() {
            writeln!(out, "{about}\n")?;
        }
        for argument in arguments {
            writeln!(out, "- `{}`: {}", usage(argument), help(argument))?;
        }
    }
    for child in command.get_subcommands() {
        describe(out, child, &format!("{path} {}", child.get_name()))?;
    }
    Ok(())
}

fn usage(argument: &Arg) -> String {
    let value = argument
        .get_value_names()
        .and_then(|names| names.first())
        .map_or_else(
            || argument.get_id().as_str().to_uppercase(),
            |name| name.to_string(),
        );
    let Some(long) = argument.get_long() else {
        return format!("<{value}>");
    };
    let mut spellings: Vec<String> = argument
        .get_short()
        .map(|short| format!("-{short}"))
        .into_iter()
        .collect();
    spellings.push(format!("--{long}"));
    spellings.extend(
        argument
            .get_visible_aliases()
            .unwrap_or_default()
            .into_iter()
            .map(|alias| format!("--{alias}")),
    );
    let spellings = spellings.join(", ");
    if argument.get_action().takes_values() {
        format!("{spellings} <{value}>")
    } else {
        spellings
    }
}

fn help(argument: &Arg) -> String {
    argument
        .get_help()
        .map_or(String::new(), ToString::to_string)
}
