use std::fmt::Display;

use clap::ValueEnum;

use crate::cli::ConfigCommand;
use crate::config::{Config, OutputFormat, TimeFormat};
use crate::context::Context;
use crate::error::{Error, Result};
use crate::output;

#[derive(Clone, Copy)]
enum Key {
    TimeFormat,
    OutputFormat,
    PageSize,
    DefaultProject,
    CurrentProfile,
}

const KEYS: [(Key, &str); 5] = [
    (Key::TimeFormat, "time_format"),
    (Key::OutputFormat, "output_format"),
    (Key::PageSize, "page_size"),
    (Key::DefaultProject, "default_project"),
    (Key::CurrentProfile, "current_profile"),
];

impl Key {
    fn parse(input: &str) -> Result<Self> {
        // C# 版の表記 (time.format、pagesize、defaultformat) も受け付ける。
        let compact: String = input
            .to_lowercase()
            .chars()
            .filter(|c| !matches!(c, '_' | '-' | '.'))
            .collect();
        match compact.as_str() {
            "timeformat" => Ok(Self::TimeFormat),
            "outputformat" | "defaultformat" => Ok(Self::OutputFormat),
            "pagesize" => Ok(Self::PageSize),
            "defaultproject" => Ok(Self::DefaultProject),
            "currentprofile" | "activeprofile" => Ok(Self::CurrentProfile),
            _ => Err(Error::invalid(format!(
                "unknown configuration key '{input}'; available keys: {}",
                KEYS.map(|(_, name)| name).join(", ")
            ))),
        }
    }

    fn get(self, config: &Config) -> String {
        match self {
            Self::TimeFormat => config.time_format.to_string(),
            Self::OutputFormat => config.output_format.to_string(),
            Self::PageSize => config
                .page_size
                .map_or(String::new(), |size| size.to_string()),
            Self::DefaultProject => config
                .profiles
                .get(config.current_profile())
                .and_then(|profile| profile.default_project.clone())
                .unwrap_or_default(),
            Self::CurrentProfile => config.current_profile().to_owned(),
        }
    }

    fn set(self, config: &mut Config, value: &str) -> Result<()> {
        match self {
            Self::TimeFormat => config.time_format = choice::<TimeFormat>(value)?,
            Self::OutputFormat => config.output_format = choice::<OutputFormat>(value)?,
            Self::PageSize => {
                let size = value.parse().ok().filter(|size| (1..=100).contains(size));
                config.page_size = Some(size.ok_or_else(|| {
                    Error::invalid("page_size must be a number between 1 and 100")
                })?);
            }
            Self::DefaultProject => {
                let name = config.current_profile().to_owned();
                config.profiles.entry(name).or_default().default_project =
                    (!value.is_empty()).then(|| value.to_owned());
            }
            Self::CurrentProfile => config.switch_profile(value)?,
        }
        Ok(())
    }
}

fn choice<T: ValueEnum + Display>(value: &str) -> Result<T> {
    T::from_str(value, true).map_err(|_| {
        let valid: Vec<String> = T::value_variants().iter().map(T::to_string).collect();
        Error::invalid(format!(
            "invalid value '{value}'; valid values: {}",
            valid.join(", ")
        ))
    })
}

pub fn run(command: Option<ConfigCommand>, ctx: &mut Context) -> Result<i32> {
    let mut config = Config::load(ctx)?;
    match command.unwrap_or(ConfigCommand::List) {
        ConfigCommand::Set { key, value } => {
            let parsed = Key::parse(&key)?;
            parsed.set(&mut config, &value)?;
            config.save(ctx)?;
            let value = parsed.get(&config);
            output::success(ctx, &format!("Configuration updated: {key} = {value}"))?;
        }
        ConfigCommand::Get { key } => {
            let value = Key::parse(&key)?.get(&config);
            writeln!(ctx.out, "{value}")?;
        }
        ConfigCommand::List => {
            let rows = KEYS.map(|(key, name)| [name.to_owned(), key.get(&config)]);
            output::table(ctx, ["Key", "Value"], rows)?;
        }
    }
    Ok(0)
}
