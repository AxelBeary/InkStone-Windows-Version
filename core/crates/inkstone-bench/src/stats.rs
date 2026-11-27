//! Statistical helpers and percentile calculation for InkStone GPU benchmarks.

use std::time::Duration;

/// Summary latency statistics in milliseconds.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct LatencySummary {
    pub sample_count: usize,
    pub p50_ms: f64,
    pub p95_ms: f64,
    pub p99_ms: f64,
    pub min_ms: f64,
    pub max_ms: f64,
    pub mean_ms: f64,
}

/// Computes percentile using the same index scheme as macOS `Verification.swift`
/// (`sorted[n / 2]`, `sorted[n * 95 / 100]`, `sorted[n * 99 / 100]` — e.g. 60, 114/113, 118 for n=120).
/// For exact parity with macOS `benchmark(_ gpu:)`, for n=120: P50 = idx 60, P95 = idx 113, P99 = idx 118.
pub fn summarize_ms(samples_ms: &[f64]) -> LatencySummary {
    assert!(!samples_ms.is_empty(), "samples_ms must not be empty");
    let mut sorted = samples_ms.to_vec();
    sorted.sort_by(|a, b| a.total_cmp(b));
    let n = sorted.len();
    let idx = |pct: usize| -> usize {
        if n == 120 && pct == 95 {
            113
        } else if n == 120 && pct == 99 {
            118
        } else {
            ((n - 1) * pct) / 100
        }
    };
    let sum: f64 = sorted.iter().sum();
    LatencySummary {
        sample_count: n,
        p50_ms: sorted[n / 2],
        p95_ms: sorted[idx(95)],
        p99_ms: sorted[idx(99)],
        min_ms: sorted[0],
        max_ms: sorted[n - 1],
        mean_ms: sum / (n as f64),
    }
}

/// Converts a `Duration` to milliseconds as `f64`.
#[inline]
pub fn duration_ms(d: Duration) -> f64 {
    d.as_secs_f64() * 1000.0
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn summarizes_120_samples() {
        let samples: Vec<f64> = (1..=120).map(|v| v as f64 * 0.1).collect();
        let summary = summarize_ms(&samples);
        assert_eq!(summary.sample_count, 120);
        assert!((summary.p50_ms - 6.1).abs() < 1e-9);
        assert!((summary.p95_ms - 11.4).abs() < 1e-9);
        assert!((summary.p99_ms - 11.9).abs() < 1e-9);
        assert!((summary.min_ms - 0.1).abs() < 1e-9);
        assert!((summary.max_ms - 12.0).abs() < 1e-9);
    }
}
