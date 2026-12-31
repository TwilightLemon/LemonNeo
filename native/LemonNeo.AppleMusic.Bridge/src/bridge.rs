use std::collections::HashMap;
use std::fmt;
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering};
use std::sync::{Arc, Mutex, OnceLock};
use std::time::{Duration, Instant};

use am_applemusic::{
    account, AppleClient, AppleTrackSource, ClientConfig, FpsKeySource, Session, SessionStore,
};
use am_audio::TrackSource;
use am_auth::{
    catalog_storefront, provision::ensure_device_state, PendingTwoFactor, SignIn, SignedIn,
};
use am_core::{AudioFormat, Codec, SourceQuality, Storefront};
use serde::Deserialize;
use serde_json::{json, Value};
use sha2::{Digest, Sha256};
use tokio::runtime::Handle;
use tokio::sync::Mutex as AsyncMutex;

const ACCOUNT_FILE: &str = "account.json";
const SESSION_FILE: &str = "session.json";
const CERT_FILE: &str = "fps_cert.der";
const STREAM_IDLE: Duration = Duration::from_secs(15 * 60);

#[derive(Debug)]
pub enum BridgeError {
    InvalidRequest(String),
    InvalidSongId,
    NotAuthenticated,
    StoreUnavailable,
    TwoFactorRejected(String),
    AuthFailed(String),
    StreamUnavailable(String),
    Internal(String),
}

impl BridgeError {
    pub fn code(&self) -> &'static str {
        match self {
            Self::InvalidRequest(_) => "invalidRequest",
            Self::InvalidSongId => "invalidSongId",
            Self::NotAuthenticated => "notAuthenticated",
            Self::StoreUnavailable => "storeUnavailable",
            Self::TwoFactorRejected(_) => "twoFactorRejected",
            Self::AuthFailed(_) => "authFailed",
            Self::StreamUnavailable(_) => "streamUnavailable",
            Self::Internal(_) => "internal",
        }
    }
}

impl fmt::Display for BridgeError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::InvalidRequest(message) => formatter.write_str(message),
            Self::InvalidSongId => formatter.write_str("The Apple Music song ID is invalid."),
            Self::NotAuthenticated => formatter.write_str("Sign in to Apple Music first."),
            Self::StoreUnavailable => formatter.write_str(
                "This Apple Music session has no Store session. Sign in with your password again.",
            ),
            Self::TwoFactorRejected(message) => formatter.write_str(message),
            Self::AuthFailed(message) => formatter.write_str(message),
            Self::StreamUnavailable(message) => formatter.write_str(message),
            Self::Internal(message) => formatter.write_str(message),
        }
    }
}

impl std::error::Error for BridgeError {}

#[derive(Debug, Clone)]
pub(crate) struct StreamSpec {
    pub(crate) song_id: String,
    pub(crate) format: AudioFormat,
    pub(crate) quality: SourceQuality,
    pub(crate) duration: Duration,
    pub(crate) frame_size: u64,
    pub(crate) data_bytes: u64,
    pub(crate) total_bytes: u64,
}

pub(crate) struct StreamEntry {
    pub(crate) spec: StreamSpec,
    pub(crate) initial: Mutex<Option<Box<dyn TrackSource>>>,
    pub(crate) closed: AtomicBool,
    pub(crate) active: AtomicUsize,
    pub(crate) last_used: Mutex<Instant>,
}

impl StreamEntry {
    pub(crate) fn is_closed(&self) -> bool {
        self.closed.load(Ordering::Acquire)
    }
}

#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
struct BeginLoginParams {
    email: String,
    password: String,
}

#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
struct VerifyLoginParams {
    code: String,
}

#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
struct OpenStreamParams {
    song_id: String,
    quality: String,
}

#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
struct CloseStreamParams {
    stream_id: String,
}

struct PendingLogin {
    sign_in: SignIn,
    pending: PendingTwoFactor,
    email: String,
}

#[derive(Debug, Default, serde::Serialize, serde::Deserialize)]
#[serde(rename_all = "camelCase")]
struct AccountMeta {
    display_name: Option<String>,
    storefront: Option<String>,
    account_id: Option<String>,
}

pub struct Bridge {
    data_dir: PathBuf,
    store: SessionStore,
    pending: AsyncMutex<Option<PendingLogin>>,
    streams: Mutex<HashMap<String, Arc<StreamEntry>>>,
    base_url: OnceLock<String>,
    runtime: Handle,
}

impl Bridge {
    pub fn new(data_dir: PathBuf, runtime: Handle) -> Self {
        let store = SessionStore::new(data_dir.join(SESSION_FILE));
        Self {
            data_dir,
            store,
            pending: AsyncMutex::new(None),
            streams: Mutex::new(HashMap::new()),
            base_url: OnceLock::new(),
            runtime,
        }
    }

    pub fn set_base_url(&self, value: String) {
        let _ = self.base_url.set(value);
    }

    pub fn start_maintenance(bridge: Arc<Self>) {
        let weak = Arc::downgrade(&bridge);
        let runtime = bridge.runtime.clone();
        runtime.spawn(async move {
            let mut tick = tokio::time::interval(Duration::from_secs(60));
            tick.tick().await;
            loop {
                tick.tick().await;
                let Some(bridge) = weak.upgrade() else {
                    break;
                };
                let expired: Vec<String> = {
                    let stream = bridge.streams.lock().unwrap_or_else(|e| e.into_inner());
                    stream
                        .iter()
                        .filter(|(_, entry)| {
                            !entry.is_closed()
                                && entry.active.load(Ordering::Acquire) == 0
                                && entry
                                    .last_used
                                    .lock()
                                    .map(|used| used.elapsed() > STREAM_IDLE)
                                    .unwrap_or(false)
                        })
                        .map(|(id, _)| id.clone())
                        .collect()
                };
                for id in expired {
                    bridge.remove_stream(&id);
                }
            }
        });
    }

    pub async fn dispatch(&self, method: &str, params: Value) -> Result<Value, BridgeError> {
        match method {
            "beginLogin" => self.begin_login(params).await,
            "verifyLogin" => self.verify_login(params).await,
            "cancelLogin" => {
                self.pending.lock().await.take();
                Ok(json!({ "cancelled": true }))
            }
            "sessionStatus" => self.session_status(),
            "signOut" => self.sign_out(),
            "openStream" => self.open_stream(params).await,
            "closeStream" => self.close_stream(params),
            "shutdown" => {
                self.close_all();
                Ok(json!({ "stopped": true }))
            }
            _ => Err(BridgeError::InvalidRequest(format!(
                "Unknown method: {method}"
            ))),
        }
    }

    async fn begin_login(&self, params: Value) -> Result<Value, BridgeError> {
        let params: BeginLoginParams = serde_json::from_value(params)
            .map_err(|error| BridgeError::InvalidRequest(error.to_string()))?;
        let email = params.email.trim();
        if email.is_empty() || !email.contains('@') || email.len() > 320 {
            return Err(BridgeError::InvalidRequest(
                "Enter your Apple Account email address.".into(),
            ));
        }
        if params.password.is_empty() {
            return Err(BridgeError::InvalidRequest(
                "Enter your Apple Account password.".into(),
            ));
        }

        ensure_device_state(&self.data_dir)
            .await
            .map_err(|error| BridgeError::AuthFailed(error.to_string()))?;
        let device_text = std::fs::read_to_string(self.data_dir.join("auth_device.json"))
            .map_err(|_| BridgeError::Internal("The native device state is missing.".into()))?;
        let device = am_auth::adi::State::from_json(&device_text)
            .map_err(|error| BridgeError::Internal(format!("Invalid device state: {error}")))?;

        let assertion = {
            let client = AppleClient::new(ClientConfig::default())
                .map_err(|error| BridgeError::AuthFailed(error.to_string()))?;
            client
                .sign_in()
                .await
                .map_err(|error| BridgeError::AuthFailed(error.to_string()))?;
            client.credentials().developer_token
        };

        let mut sign_in = SignIn::new(email.to_string(), params.password)
            .map_err(|error| BridgeError::AuthFailed(error.to_string()))?
            .with_device(device)
            .with_assertion(assertion);
        if let Ok(text) = std::fs::read_to_string(self.data_dir.join("store_device.json")) {
            if let Ok(store) = am_auth::adi::State::from_json(&text) {
                sign_in = sign_in.with_store_device(store);
            }
        }
        if let Some(store) = self.store.load().and_then(|session| session.store) {
            sign_in = sign_in.with_store_session(store);
        }

        let outcome = sign_in
            .begin()
            .await
            .map_err(|error| BridgeError::AuthFailed(error.to_string()))?;
        match outcome {
            am_auth::Outcome::Done(signed) => {
                *self.pending.lock().await = None;
                self.finish_login(email, signed).await
            }
            am_auth::Outcome::NeedsSetup(step) => Err(BridgeError::AuthFailed(format!(
                "Apple asks for an account setup step before this sign-in can continue: {step}"
            ))),
            am_auth::Outcome::TwoFactor(pending) => {
                let sms = pending.sms.as_ref().map(|phone| phone.number.clone());
                let code_sent = pending.code_sent;
                *self.pending.lock().await = Some(PendingLogin {
                    sign_in,
                    pending,
                    email: email.to_string(),
                });
                Ok(json!({
                    "status": "twoFactor",
                    "codeSent": code_sent,
                    "smsNumber": sms,
                }))
            }
        }
    }

    async fn verify_login(&self, params: Value) -> Result<Value, BridgeError> {
        let params: VerifyLoginParams = serde_json::from_value(params)
            .map_err(|error| BridgeError::InvalidRequest(error.to_string()))?;
        let code = params.code.trim();
        if code.is_empty() || code.len() > 16 {
            return Err(BridgeError::InvalidRequest(
                "Enter the verification code Apple sent.".into(),
            ));
        }

        let guard = self.pending.lock().await;
        let Some(pending) = guard.as_ref() else {
            return Err(BridgeError::AuthFailed(
                "The Apple sign-in challenge has expired. Start again.".into(),
            ));
        };
        let result = pending.sign_in.verify(pending.pending.clone(), code).await;
        match result {
            Ok(signed) => {
                let email = pending.email.clone();
                drop(guard);
                *self.pending.lock().await = None;
                self.finish_login(&email, signed).await
            }
            Err(error) => {
                if matches!(error, am_auth::AuthError::BadTwoFactorCode) {
                    Err(BridgeError::TwoFactorRejected(error.to_string()))
                } else {
                    Err(BridgeError::AuthFailed(error.to_string()))
                }
            }
        }
    }

    async fn finish_login(&self, email: &str, signed: SignedIn) -> Result<Value, BridgeError> {
        let mut session = Session::new(signed.media_user_token, "pending");
        session.storefront = signed
            .storefront
            .as_deref()
            .and_then(|value| catalog_storefront(Some(value)))
            .or_else(|| signed.storefront.clone());
        session.store = signed.store.clone();

        let mut config = ClientConfig::default();
        if let Some(storefront) = &session.storefront {
            config.storefront = Storefront::new(storefront);
        }
        let client =
            AppleClient::new(config).map_err(|error| BridgeError::AuthFailed(error.to_string()))?;
        client.set_credentials(session.credentials());
        client
            .sign_in()
            .await
            .map_err(|error| BridgeError::AuthFailed(error.to_string()))?;
        let credentials = client.credentials();
        session.developer_token = credentials.developer_token;
        session.expires_at = credentials.expires_at.and_then(|time| {
            time.duration_since(std::time::UNIX_EPOCH)
                .ok()
                .map(|duration| duration.as_secs())
        });

        let info = account::validate(&client)
            .await
            .map_err(|error| BridgeError::AuthFailed(error.to_string()))?;
        session.storefront = Some(info.storefront.clone());
        if session.store.is_none() {
            return Err(BridgeError::AuthFailed(
                "Apple signed in, but did not issue the Store session needed for lossless playback. Try again later."
                    .into(),
            ));
        }

        self.store.save(&session).map_err(|error| {
            BridgeError::Internal(format!("Could not save the session: {error}"))
        })?;

        let meta = AccountMeta {
            display_name: signed
                .display_name
                .clone()
                .or_else(|| Some(email.to_string())),
            storefront: Some(info.storefront.clone()),
            account_id: Some(account_fingerprint(&session.user_token)),
        };
        self.write_account(&meta)?;
        Ok(json!({
            "status": "signedIn",
            "accountName": meta.display_name,
            "accountId": meta.account_id,
            "storefront": meta.storefront,
            "userToken": session.user_token,
        }))
    }

    fn session_status(&self) -> Result<Value, BridgeError> {
        let Some(session) = self.store.load() else {
            return Ok(json!({ "signedIn": false }));
        };
        let meta = self.read_account().unwrap_or_default();
        Ok(json!({
            "signedIn": !session.user_token.is_empty(),
            "accountName": meta.display_name,
            "accountId": meta.account_id,
            "storefront": session.storefront,
            "hasStoreSession": session.store.is_some() && !session.web_only,
            "userToken": session.user_token,
        }))
    }

    fn sign_out(&self) -> Result<Value, BridgeError> {
        self.close_all();
        self.store.clear().map_err(|error| {
            BridgeError::Internal(format!("Could not remove the session: {error}"))
        })?;
        let _ = std::fs::remove_file(self.data_dir.join(ACCOUNT_FILE));
        Ok(json!({ "signedIn": false }))
    }

    async fn open_stream(&self, params: Value) -> Result<Value, BridgeError> {
        let params: OpenStreamParams = serde_json::from_value(params)
            .map_err(|error| BridgeError::InvalidRequest(error.to_string()))?;
        if !valid_song_id(&params.song_id) {
            return Err(BridgeError::InvalidSongId);
        }
        let format = parse_format(&params.quality)?;
        let session = self.require_store_session()?;
        let client = apple_client(&session)?;
        let keys = Arc::new(FpsKeySource::new(
            client.http_client(),
            self.store.clone(),
            self.data_dir.join(CERT_FILE),
        ));
        let source =
            AppleTrackSource::open(&client, &params.song_id, keys, None, format, None, None)
                .await
                .map_err(|error| BridgeError::StreamUnavailable(error.to_string()))?;
        let quality = TrackSource::quality(&source);
        let duration = TrackSource::duration(&source).ok_or_else(|| {
            BridgeError::StreamUnavailable("The stream has no known duration.".into())
        })?;
        let spec = stream_spec(&params.song_id, format, quality, duration)?;

        let token = uuid::Uuid::new_v4().simple().to_string();
        let entry = Arc::new(StreamEntry {
            spec,
            initial: Mutex::new(Some(Box::new(source))),
            closed: AtomicBool::new(false),
            active: AtomicUsize::new(0),
            last_used: Mutex::new(Instant::now()),
        });
        self.streams
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .insert(token.clone(), entry.clone());
        let base = self.base_url.get().ok_or_else(|| {
            BridgeError::Internal("The loopback stream server is not ready.".into())
        })?;
        Ok(json!({
            "streamId": token,
            "url": format!("{base}/s/{token}/audio.wav"),
            "sampleRate": entry.spec.quality.sample_rate,
            "channels": entry.spec.quality.channels.count(),
            "bitsPerSample": entry.spec.quality.bit_depth(),
            "durationMs": entry.spec.duration.as_millis() as u64,
            "quality": quality_tier(&entry.spec.quality),
            "codec": entry.spec.quality.codec.as_str(),
        }))
    }

    fn close_stream(&self, params: Value) -> Result<Value, BridgeError> {
        let params: CloseStreamParams = serde_json::from_value(params)
            .map_err(|error| BridgeError::InvalidRequest(error.to_string()))?;
        self.remove_stream(&params.stream_id);
        Ok(json!({ "closed": true }))
    }

    fn remove_stream(&self, token: &str) {
        if let Some(entry) = self
            .streams
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .remove(token)
        {
            entry.closed.store(true, Ordering::Release);
            if let Ok(mut initial) = entry.initial.lock() {
                initial.take();
            }
        }
    }

    pub fn close_all(&self) {
        let entries: Vec<Arc<StreamEntry>> = self
            .streams
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .drain()
            .map(|(_, entry)| entry)
            .collect();
        for entry in entries {
            entry.closed.store(true, Ordering::Release);
            if let Ok(mut initial) = entry.initial.lock() {
                initial.take();
            }
        }
    }

    pub(crate) fn find_stream(&self, token: &str) -> Option<Arc<StreamEntry>> {
        self.streams
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .get(token)
            .cloned()
    }

    #[cfg(test)]
    pub(crate) fn insert_test_stream(&self, token: String, entry: Arc<StreamEntry>) {
        self.streams
            .lock()
            .unwrap_or_else(|error| error.into_inner())
            .insert(token, entry);
    }

    pub(crate) fn reopen_source(
        &self,
        entry: &StreamEntry,
    ) -> Result<AppleTrackSource, BridgeError> {
        let session = self.require_store_session()?;
        let client = apple_client(&session)?;
        let keys = Arc::new(FpsKeySource::new(
            client.http_client(),
            self.store.clone(),
            self.data_dir.join(CERT_FILE),
        ));
        self.runtime
            .block_on(AppleTrackSource::open(
                &client,
                &entry.spec.song_id,
                keys,
                None,
                entry.spec.format,
                None,
                None,
            ))
            .map_err(|error| BridgeError::StreamUnavailable(error.to_string()))
    }

    fn require_store_session(&self) -> Result<Session, BridgeError> {
        let Some(session) = self.store.load() else {
            return Err(BridgeError::NotAuthenticated);
        };
        if session.web_only || session.store.is_none() {
            return Err(BridgeError::StoreUnavailable);
        }
        Ok(session)
    }

    fn read_account(&self) -> Option<AccountMeta> {
        let text = std::fs::read_to_string(self.data_dir.join(ACCOUNT_FILE)).ok()?;
        serde_json::from_str(&text).ok()
    }

    fn write_account(&self, meta: &AccountMeta) -> Result<(), BridgeError> {
        let text = serde_json::to_string(meta)
            .map_err(|error| BridgeError::Internal(format!("account metadata: {error}")))?;
        std::fs::write(self.data_dir.join(ACCOUNT_FILE), text)
            .map_err(|error| BridgeError::Internal(format!("account metadata: {error}")))
    }
}

fn apple_client(session: &Session) -> Result<AppleClient, BridgeError> {
    let mut config = ClientConfig::default();
    if let Some(storefront) = &session.storefront {
        config.storefront = Storefront::new(storefront);
    }
    let client = AppleClient::new(config)
        .map_err(|error| BridgeError::Internal(format!("Apple client: {error}")))?;
    client.set_credentials(session.credentials());
    Ok(client)
}

fn valid_song_id(value: &str) -> bool {
    !value.is_empty() && value.len() <= 24 && value.bytes().all(|byte| byte.is_ascii_digit())
}

fn parse_format(value: &str) -> Result<AudioFormat, BridgeError> {
    match value.to_ascii_lowercase().as_str() {
        "hires" | "automatic" => Ok(AudioFormat::HiRes),
        "lossless" => Ok(AudioFormat::Lossless),
        "normal" | "high" | "medium" | "low" => Ok(AudioFormat::Normal),
        _ => Err(BridgeError::InvalidRequest(format!(
            "Unknown Apple Music quality: {value}"
        ))),
    }
}

pub(crate) fn stream_spec(
    song_id: &str,
    format: AudioFormat,
    quality: SourceQuality,
    duration: Duration,
) -> Result<StreamSpec, BridgeError> {
    if duration.is_zero() {
        return Err(BridgeError::StreamUnavailable(
            "The stream has no known duration.".into(),
        ));
    }
    let bits = quality
        .sample_kind
        .bit_depth()
        .filter(|bits| matches!(bits, 16 | 24 | 32))
        .ok_or_else(|| {
            BridgeError::StreamUnavailable(format!(
                "Unsupported decoded sample format: {}",
                quality.sample_kind.as_str()
            ))
        })?;
    let channels = u16::from(quality.channels.count());
    if channels == 0 {
        return Err(BridgeError::StreamUnavailable(
            "The stream has no channels.".into(),
        ));
    }
    let frame_size = u64::from(channels) * u64::from(bits / 8);
    let total_frames = (duration.as_secs_f64() * f64::from(quality.sample_rate)).round() as u64;
    if total_frames == 0 || quality.sample_rate == 0 {
        return Err(BridgeError::StreamUnavailable(
            "The stream is empty.".into(),
        ));
    }
    let data_bytes = total_frames
        .checked_mul(frame_size)
        .ok_or_else(|| BridgeError::StreamUnavailable("The stream is too long.".into()))?;
    let total_bytes = 44u64
        .checked_add(data_bytes)
        .and_then(|value| value.checked_add(data_bytes & 1))
        .ok_or_else(|| BridgeError::StreamUnavailable("The stream is too long.".into()))?;
    if total_bytes - 8 > u64::from(u32::MAX) {
        return Err(BridgeError::StreamUnavailable(
            "The Apple Music stream is longer than the WAV format can describe.".into(),
        ));
    }
    Ok(StreamSpec {
        song_id: song_id.to_string(),
        format,
        quality,
        duration,
        frame_size,
        data_bytes,
        total_bytes,
    })
}

fn quality_tier(quality: &SourceQuality) -> &'static str {
    if quality.codec.is_lossless() {
        if quality.sample_kind.bit_depth().unwrap_or(16) > 16 || quality.sample_rate > 48_000 {
            "hires"
        } else {
            "lossless"
        }
    } else if quality.codec == Codec::Aac {
        "high"
    } else {
        "low"
    }
}

fn account_fingerprint(user_token: &str) -> String {
    let digest = Sha256::digest(user_token.as_bytes());
    digest[..12]
        .iter()
        .map(|byte| format!("{byte:02x}"))
        .collect()
}

pub(crate) fn wav_header(spec: &StreamSpec) -> [u8; 44] {
    let bits = spec.quality.bit_depth().unwrap_or(16) as u16;
    let channels = spec.quality.channels.count() as u16;
    let rate = spec.quality.sample_rate;
    let block_align = channels * (bits / 8);
    let byte_rate = rate * u32::from(block_align);
    let data_len = u32::try_from(spec.data_bytes).unwrap_or(u32::MAX);
    let riff_len = u32::try_from(spec.total_bytes - 8).unwrap_or(u32::MAX);
    let mut header = [0u8; 44];
    header[0..4].copy_from_slice(b"RIFF");
    header[4..8].copy_from_slice(&riff_len.to_le_bytes());
    header[8..12].copy_from_slice(b"WAVE");
    header[12..16].copy_from_slice(b"fmt ");
    header[16..20].copy_from_slice(&16u32.to_le_bytes());
    header[20..22].copy_from_slice(&1u16.to_le_bytes());
    header[22..24].copy_from_slice(&channels.to_le_bytes());
    header[24..28].copy_from_slice(&rate.to_le_bytes());
    header[28..32].copy_from_slice(&byte_rate.to_le_bytes());
    header[32..34].copy_from_slice(&block_align.to_le_bytes());
    header[34..36].copy_from_slice(&bits.to_le_bytes());
    header[36..40].copy_from_slice(b"data");
    header[40..44].copy_from_slice(&data_len.to_le_bytes());
    header
}

#[cfg(test)]
mod tests {
    use super::*;
    use am_core::{ChannelLayout, SampleKind};

    fn hi_res() -> SourceQuality {
        SourceQuality::new(Codec::Alac, SampleKind::S24, 192_000, ChannelLayout::Stereo)
    }

    #[test]
    fn hi_res_wav_header_keeps_every_declared_parameter() {
        let spec = stream_spec(
            "1440833098",
            AudioFormat::HiRes,
            hi_res(),
            Duration::from_secs(10),
        )
        .expect("spec");
        assert_eq!(spec.frame_size, 6);
        assert_eq!(spec.data_bytes, 192_000 * 6 * 10);
        let header = wav_header(&spec);
        assert_eq!(&header[0..4], b"RIFF");
        assert_eq!(&header[8..12], b"WAVE");
        assert_eq!(&header[36..40], b"data");
        assert_eq!(u16::from_le_bytes([header[22], header[23]]), 2);
        assert_eq!(
            u32::from_le_bytes(header[24..28].try_into().unwrap()),
            192_000
        );
        assert_eq!(u16::from_le_bytes([header[34], header[35]]), 24);
        assert_eq!(
            u32::from_le_bytes(header[40..44].try_into().unwrap()) as u64,
            spec.data_bytes
        );
    }

    #[test]
    fn odd_pcm_length_has_a_wav_padding_byte() {
        let quality = SourceQuality::new(Codec::Alac, SampleKind::S24, 44_100, ChannelLayout::Mono);
        let spec = stream_spec(
            "1",
            AudioFormat::Lossless,
            quality,
            Duration::from_secs_f64(1.0 / 44_100.0),
        )
        .expect("spec");
        assert_eq!(spec.data_bytes, 3);
        assert_eq!(spec.total_bytes, 48);
    }

    #[test]
    fn quality_mapping_matches_the_host_tiers() {
        assert_eq!(quality_tier(&hi_res()), "hires");
        assert_eq!(
            quality_tier(&SourceQuality::new(
                Codec::Alac,
                SampleKind::S16,
                44_100,
                ChannelLayout::Stereo
            )),
            "lossless"
        );
        assert_eq!(
            quality_tier(&SourceQuality::new(
                Codec::Aac,
                SampleKind::S16,
                48_000,
                ChannelLayout::Stereo
            )),
            "high"
        );
    }

    #[test]
    fn ids_and_requested_qualities_are_strict() {
        assert!(valid_song_id("1440833098"));
        assert!(!valid_song_id("i.123"));
        assert!(!valid_song_id(""));
        assert!(!valid_song_id("123x"));
        assert_eq!(parse_format("hires").unwrap(), AudioFormat::HiRes);
        assert_eq!(parse_format("lossless").unwrap(), AudioFormat::Lossless);
        assert_eq!(parse_format("high").unwrap(), AudioFormat::Normal);
        assert!(parse_format("ultra").is_err());
    }
}
