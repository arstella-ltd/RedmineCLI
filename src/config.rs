use std::collections::BTreeMap;
use std::fmt;
use std::fs;
use std::io::ErrorKind;
use std::path::PathBuf;

use clap::ValueEnum;
use serde::de::DeserializeOwned;
use serde::{Deserialize, Serialize};
use url::Url;

use crate::context::Context;
use crate::error::{Error, Result};
use crate::private_file::{self, Access};

const DEFAULT_PROFILE: &str = "default";

/// `config.yml` の内容。API キーはここに含めない。
#[derive(Debug, Default, Serialize, Deserialize)]
#[serde(default)]
pub struct Config {
    #[serde(alias = "currentProfile")]
    current_profile: String,
    pub profiles: BTreeMap<String, Profile>,
    pub time_format: TimeFormat,
    pub output_format: OutputFormat,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub page_size: Option<u32>,
    /// C# 版が書いた設定。読み込み時に上の項目へ移し、書き戻さない。
    #[serde(skip_serializing)]
    preferences: Option<LegacyPreferences>,
}

#[derive(Debug, Default, Clone, Serialize, Deserialize)]
#[serde(default)]
pub struct Profile {
    pub url: String,
    pub auth_storage: AuthStorage,
    #[serde(alias = "userName", skip_serializing_if = "Option::is_none")]
    pub user_name: Option<String>,
    #[serde(alias = "defaultProject", skip_serializing_if = "Option::is_none")]
    pub default_project: Option<String>,
}

#[derive(Debug, Default, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum AuthStorage {
    #[default]
    Keyring,
    File,
}

#[derive(Debug, Default, Clone, Copy, PartialEq, Eq, Serialize, Deserialize, ValueEnum)]
#[serde(rename_all = "lowercase")]
pub enum TimeFormat {
    #[default]
    Relative,
    Absolute,
    Utc,
}

#[derive(Debug, Default, Clone, Copy, PartialEq, Eq, Serialize, Deserialize, ValueEnum)]
#[serde(rename_all = "lowercase")]
pub enum OutputFormat {
    #[default]
    Table,
    Json,
}

impl fmt::Display for TimeFormat {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str(match self {
            Self::Relative => "relative",
            Self::Absolute => "absolute",
            Self::Utc => "utc",
        })
    }
}

impl fmt::Display for OutputFormat {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str(match self {
            Self::Table => "table",
            Self::Json => "json",
        })
    }
}

#[derive(Debug, Default, Deserialize)]
#[serde(default, rename_all = "camelCase")]
struct LegacyPreferences {
    default_format: String,
    time: LegacyTime,
}

#[derive(Debug, Default, Deserialize)]
#[serde(default)]
struct LegacyTime {
    format: String,
}

impl Config {
    pub fn load(ctx: &Context) -> Result<Self> {
        let mut config: Self = load_yaml(ctx, "config.yml")?;
        if let Some(legacy) = config.preferences.take() {
            // C# 版は大文字小文字を区別せず、未知の値を既定値として扱っていた。
            config.time_format =
                TimeFormat::from_str(&legacy.time.format, true).unwrap_or_default();
            config.output_format =
                OutputFormat::from_str(&legacy.default_format, true).unwrap_or_default();
        }
        Ok(config)
    }

    pub fn save(&self, ctx: &Context) -> Result<()> {
        save_yaml(ctx, "config.yml", self, Access::Default)
    }

    pub fn current_profile(&self) -> &str {
        if self.current_profile.is_empty() {
            DEFAULT_PROFILE
        } else {
            &self.current_profile
        }
    }

    pub fn switch_profile(&mut self, name: &str) -> Result<()> {
        if !self.profiles.contains_key(name) {
            return Err(Error::invalid(format!("profile '{name}' does not exist")));
        }
        name.clone_into(&mut self.current_profile);
        Ok(())
    }
}

/// `credentials.yml` の内容。`--insecure-storage` で保存したプロファイルの API キーだけを持つ。
/// `profiles` は、キーを確かめた接続先に結び付けるため `<正規化した URL>|<プロファイル名>` で引く。
#[derive(Default, Serialize, Deserialize)]
#[serde(default)]
pub struct Credentials {
    pub profiles: BTreeMap<String, Credential>,
}

#[derive(Serialize, Deserialize)]
pub struct Credential {
    pub api_key: String,
}

impl Credentials {
    pub fn load(ctx: &Context) -> Result<Self> {
        load_yaml(ctx, "credentials.yml")
    }

    /// 残るキーがなければ、空のファイルを残さず削除する。
    pub fn save(&self, ctx: &Context) -> Result<()> {
        if self.profiles.is_empty() {
            let path = directory(ctx)?.join("credentials.yml");
            return private_file::remove(&path)
                .map_err(Error::io(format!("could not remove {}", path.display())));
        }
        save_yaml(ctx, "credentials.yml", self, Access::OwnerOnly)
    }
}

pub fn directory(ctx: &Context) -> Result<PathBuf> {
    if let Some(path) = ctx.var("REDMINE_CONFIG_DIR") {
        return Ok(path.into());
    }
    let (variable, below) = if cfg!(windows) {
        ("APPDATA", "redmine")
    } else {
        ("HOME", ".config/redmine")
    };
    let base = ctx.var(variable).ok_or_else(|| {
        Error::invalid(format!(
            "cannot locate the config directory: set {variable} or REDMINE_CONFIG_DIR"
        ))
    })?;
    Ok(PathBuf::from(base).join(below))
}

fn load_yaml<T: Default + DeserializeOwned>(ctx: &Context, name: &str) -> Result<T> {
    let path = directory(ctx)?.join(name);
    let text = match fs::read_to_string(&path) {
        Ok(text) => text,
        Err(error) if error.kind() == ErrorKind::NotFound => return Ok(T::default()),
        Err(error) => {
            return Err(Error::io(format!("could not read {}", path.display()))(
                error,
            ));
        }
    };
    if text.trim().is_empty() {
        return Ok(T::default());
    }
    // YAML のエラーは値を引用することがあるため、API キーを含みうる本文は出さず位置だけを示す。
    yaml_serde::from_str(&text).map_err(|error| {
        let position = error.location().map_or(String::new(), |at| {
            format!(" at line {} column {}", at.line(), at.column())
        });
        Error::invalid(format!("{} is not valid{position}", path.display()))
    })
}

fn save_yaml<T: Serialize>(ctx: &Context, name: &str, value: &T, access: Access) -> Result<()> {
    let path = directory(ctx)?.join(name);
    let action = format!("could not write {}", path.display());
    let text = yaml_serde::to_string(value)
        .map_err(|error| Error::invalid(format!("{action}: {error}")))?;
    private_file::replace(&path, &text, access).map_err(Error::io(action))
}

/// 正規化した Redmine の基底 URL。末尾の `/`、クエリ、フラグメントを持たず、サブパスは保つ。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct BaseUrl(String);

impl BaseUrl {
    pub fn parse(input: &str) -> Result<Self> {
        let invalid =
            || Error::invalid(format!("'{input}' is not a valid HTTP or HTTPS server URL"));
        let mut url = Url::parse(input.trim()).map_err(|_| invalid())?;
        if !matches!(url.scheme(), "http" | "https") || !url.has_host() {
            return Err(invalid());
        }
        if !url.username().is_empty() || url.password().is_some() {
            return Err(Error::invalid(
                "the server URL must not contain a user name or password",
            ));
        }
        url.set_query(None);
        url.set_fragment(None);
        Ok(Self(url.as_str().trim_end_matches('/').to_owned()))
    }

    pub fn as_str(&self) -> &str {
        &self.0
    }

    /// 基底 URL のサブパスの下に `path` をつなぐ。
    pub fn join(&self, path: &str) -> Url {
        Url::parse(&format!("{}/{path}", self.0))
            .expect("a path appended to a parsed base URL is a valid URL")
    }
}

impl fmt::Display for BaseUrl {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str(&self.0)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn base_url_is_normalized_and_keeps_the_subpath() {
        let base = BaseUrl::parse(" HTTPS://Example.COM:443/redmine/?a=b#c ").unwrap();
        assert_eq!(base.as_str(), "https://example.com/redmine");
        assert_eq!(
            base.join("issues.json").as_str(),
            "https://example.com/redmine/issues.json"
        );
        assert_eq!(
            BaseUrl::parse("http://localhost:3000/").unwrap().as_str(),
            "http://localhost:3000"
        );
    }

    #[test]
    fn base_url_rejects_other_schemes_and_embedded_credentials() {
        for input in [
            "example.com",
            "ftp://example.com",
            "https://u:p@example.com",
            "",
        ] {
            assert!(BaseUrl::parse(input).is_err(), "{input}");
        }
    }

    #[test]
    fn csharp_config_is_read_without_its_api_key() {
        let config: Config = yaml_serde::from_str(
            "currentProfile: work\nprofiles:\n  work:\n    name: work\n    url: https://r.example\n    apiKey: c2VjcmV0\n    defaultProject: null\n    userName: null\npreferences:\n  time:\n    format: utc\n",
        )
        .unwrap();
        assert_eq!(config.current_profile(), "work");
        assert_eq!(config.profiles["work"].url, "https://r.example");
        assert_eq!(config.profiles["work"].auth_storage, AuthStorage::Keyring);
        assert!(!yaml_serde::to_string(&config).unwrap().contains("c2VjcmV0"));
    }
}
