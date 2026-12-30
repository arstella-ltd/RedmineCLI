use jiff::Timestamp;
use jiff::tz::TimeZone;

use crate::config::TimeFormat;

/// Redmine の時刻を表示用に整える。解釈できない値は、情報を落とさないようそのまま返す。
pub fn format(value: &str, format: TimeFormat, now: Timestamp) -> String {
    let Ok(time) = value.parse::<Timestamp>() else {
        return value.to_owned();
    };
    match format {
        TimeFormat::Relative => relative(now.duration_since(time).as_mins()),
        TimeFormat::Absolute => time
            .to_zoned_datetime(TimeZone::system())
            .strftime("%Y-%m-%d %H:%M")
            .to_string(),
        TimeFormat::Utc => time.strftime("%Y-%m-%d %H:%M:%S UTC").to_string(),
    }
}

fn relative(minutes: i64) -> String {
    let (amount, unit) = match minutes {
        ..1 => return "less than a minute ago".to_owned(),
        minutes @ 1..60 => (minutes, "minute"),
        minutes @ 60..1440 => (minutes / 60, "hour"),
        minutes => match minutes / 1440 {
            days @ ..30 => (days, "day"),
            days @ 30..365 => (days / 30, "month"),
            days => (days / 365, "year"),
        },
    };
    let plural = if amount == 1 { "" } else { "s" };
    format!("about {amount} {unit}{plural} ago")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn formats_relative_and_utc_times() {
        let now = "2026-01-31T12:00:00Z".parse().unwrap();
        for (value, expected) in [
            ("2026-01-31T11:59:30Z", "less than a minute ago"),
            ("2026-01-31T11:59:00Z", "about 1 minute ago"),
            ("2026-01-31T10:00:00Z", "about 2 hours ago"),
            ("2026-01-30T12:00:00Z", "about 1 day ago"),
            ("2025-11-30T12:00:00Z", "about 2 months ago"),
            ("2024-01-01T00:00:00Z", "about 2 years ago"),
            ("not a time", "not a time"),
        ] {
            assert_eq!(format(value, TimeFormat::Relative, now), expected);
        }
        assert_eq!(
            format("2026-01-31T21:00:00+09:00", TimeFormat::Utc, now),
            "2026-01-31 12:00:00 UTC"
        );
    }
}
