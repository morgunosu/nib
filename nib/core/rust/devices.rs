use crate::parsers::ParserId;
pub struct Id {
    pub vid: u16,
    pub pid: u16,
    pub input: i32,
    pub output: i32,
    pub interface: i32,
    pub parser: ParserId,
    pub strings: &'static [u8],
    pub patterns: &'static [(u8, &'static str)],
    pub features: &'static [&'static [u8]],
    pub writes: &'static [&'static [u8]],
}
pub struct AuxId {
    pub vid: u16,
    pub pid: u16,
    pub input: u16,
    pub output: i32,
    pub kind: AuxKind,
    pub strings: &'static [u8],
}
#[derive(Clone, Copy)]
pub enum AuxKind {
    Wacom64,
    Bamboo,
    Generic,
    Intuos,
    XpPen,
}
impl AuxKind {
    // OTD dedicated key reports. Touch-only packets must preserve held keys.
    pub fn buttons(self, b: &[u8]) -> Option<u32> {
        match self {
            Self::Wacom64 => {
                if b.len() != 64 || b[2] == 0x81 || b[1] > 8 {
                    return None;
                }
                (0..usize::from(b[1]))
                    .map(|i| 2 + i * 8)
                    .filter(|&i| b[i] == 0x80)
                    .next_back()
                    .map(|i| u32::from(b[i + 1] & 15))
            }
            Self::Bamboo if b.len() >= 5 && b[0] == 2 => Some(b[1].into()),
            Self::Intuos if b.len() >= 5 && b[0] == 0x11 => Some(b[1].into()),
            Self::Generic => Some(u32::from(*b.get(3)? & 15)),
            Self::XpPen if b.len() >= 8 => Some(u32::from_le_bytes([b[1], b[2], b[3] & 15, 0])),
            _ => None,
        }
    }
}
pub struct Tablet {
    pub name: &'static str,
    pub area: [f64; 4],
    pub pressure: u32,
    pub buttons: u32,
    pub aux: u32,
    pub extra: &'static [AuxId],
    pub delay: u64,
    pub verified: bool,
    pub ids: &'static [Id],
}
pub static TABLETS: &[Tablet] = include!("catalog.in");

/// The OTD catalog contains a whole-pattern negative lookahead for a firmware date.
/// Apply the negation outside the regex engine, retaining its start anchor.
pub fn matches_string(pattern: &str, value: &str) -> Result<bool, regex::Error> {
    if let Some(body) = pattern
        .strip_prefix("^(?!")
        .and_then(|s| s.strip_suffix(')'))
    {
        return Ok(!regex::Regex::new(&format!("^(?:{body})"))?.is_match(value));
    }
    Ok(regex::Regex::new(pattern)?.is_match(value))
}
