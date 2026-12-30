use std::io;

use thiserror::Error;

pub type Result<T> = std::result::Result<T, Error>;

#[derive(Debug, Error)]
pub enum Error {
    /// 引数や設定値の誤り。
    #[error("{0}")]
    Invalid(String),
    #[error("{0}")]
    NotAuthenticated(String),
    #[error("could not access the OS keyring")]
    Keyring(#[source] Box<dyn std::error::Error + Send + Sync>),
    #[error("{message}")]
    Api { status: u16, message: String },
    #[error("could not reach {url}: {source}")]
    Network {
        url: String,
        source: Box<ureq::Error>,
    },
    #[error("unexpected response from {url}: {source}")]
    Decode {
        url: String,
        source: serde_json::Error,
    },
    #[error("{action}: {source}")]
    Io { action: String, source: io::Error },
    /// 標準出力への書き込み失敗。
    #[error("could not write output: {0}")]
    Output(#[from] io::Error),
}

impl Error {
    pub fn invalid(message: impl Into<String>) -> Self {
        Self::Invalid(message.into())
    }

    pub fn io(action: impl Into<String>) -> impl FnOnce(io::Error) -> Self {
        let action = action.into();
        move |source| Self::Io { action, source }
    }

    /// 404 を、対象を名指しするメッセージに置き換える。
    pub fn or_not_found(self, what: impl std::fmt::Display) -> Self {
        match self {
            Self::Api { status: 404, .. } => Self::Api {
                status: 404,
                message: format!("{what} not found"),
            },
            other => other,
        }
    }

    pub fn hint(&self) -> Option<&'static str> {
        match self {
            Self::NotAuthenticated(_) | Self::Api { status: 401, .. } => {
                Some("Run 'redmine auth login' to authenticate.")
            }
            Self::Keyring(_) => Some(
                "Unlock or enable the OS keyring and retry, or run 'redmine auth login --insecure-storage' to store the API key in a file.",
            ),
            Self::Api { status: 403, .. } => Some("Check the permissions of your Redmine account."),
            Self::Network { .. } => Some("Check your network connection and the Redmine URL."),
            Self::Decode { .. } => {
                Some("Check that the configured URL points at the root of a Redmine server.")
            }
            _ => None,
        }
    }
}
