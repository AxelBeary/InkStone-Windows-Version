//! Error types for `inkstone-io`.

use thiserror::Error;

/// Unified result alias for `inkstone-io` operations.
pub type IoResult<T> = std::result::Result<T, IoError>;

/// Errors returned by `.inkstone` native storage, PSD import, image codecs, and library persistence.
#[derive(Debug, Error)]
pub enum IoError {
    /// Underlying filesystem or stream I/O failure.
    #[error("I/O error: {0}")]
    Io(#[from] std::io::Error),

    /// JSON serialization or deserialization error.
    #[error("JSON error: {0}")]
    Json(#[from] serde_json::Error),

    /// Invalid arguments (out-of-range dimensions, empty title, invalid color space, etc.).
    #[error("Invalid argument: {0}")]
    InvalidArg(String),

    /// Corrupt, truncated, or unsupported binary format / checksum mismatch.
    #[error("Format error: {0}")]
    Format(String),

    /// Referenced project, stack, preset, or layer was not found.
    #[error("Not found: {0}")]
    NotFound(String),

    /// Unsupported feature or codec variant.
    #[error("Unsupported: {0}")]
    Unsupported(String),
}
