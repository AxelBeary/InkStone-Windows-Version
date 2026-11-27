//! Error types for `inkstone-engine`, mapped cleanly to `InkStatus` at the FFI boundary.

use thiserror::Error;

#[derive(Debug, Error)]
pub enum InkError {
    #[error("空指针参数: {0}")]
    NullPointer(String),

    #[error("无效参数: {0}")]
    InvalidArg(String),

    #[error("无效状态: {0}")]
    InvalidState(String),

    #[error("未找到: {0}")]
    NotFound(String),

    #[error("GPU 错误: {0}")]
    Gpu(String),

    #[error("I/O 错误: {0}")]
    Io(String),

    #[error("格式错误: {0}")]
    Format(String),

    #[error("内存不足: {0}")]
    OutOfMemory(String),

    #[error("图层已锁定: {0}")]
    Locked(String),

    #[error("不支持的操作: {0}")]
    Unsupported(String),
}

impl InkError {
    pub fn msg(text: impl Into<String>) -> Self {
        Self::InvalidState(text.into())
    }
}

impl From<std::io::Error> for InkError {
    fn from(err: std::io::Error) -> Self {
        Self::Io(err.to_string())
    }
}

impl From<serde_json::Error> for InkError {
    fn from(err: serde_json::Error) -> Self {
        Self::Format(err.to_string())
    }
}

pub type InkResult<T> = Result<T, InkError>;
