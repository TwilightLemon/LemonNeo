use std::io::{self, Read};
use std::sync::atomic::Ordering;
use std::sync::Arc;
use std::time::{Duration, Instant};

use am_audio::TrackSource;
use axum::body::Body;
use axum::extract::{Request, State};
use axum::http::{header, Method, StatusCode};
use axum::response::{IntoResponse, Response};
use axum::routing::any;
use axum::Router;
use bytes::Bytes;
use tokio::net::TcpListener;
use tokio::sync::mpsc;
use tokio_stream::wrappers::ReceiverStream;

use crate::bridge::{wav_header, Bridge, BridgeError, StreamEntry};

const WAV_HEADER_LEN: u64 = 44;

pub async fn start(bridge: Arc<Bridge>) -> Result<u16, String> {
    let listener = TcpListener::bind(("127.0.0.1", 0))
        .await
        .map_err(|error| format!("bind the loopback stream server: {error}"))?;
    let port = listener
        .local_addr()
        .map_err(|error| format!("loopback stream address: {error}"))?
        .port();
    let app = Router::new().fallback(any(handle)).with_state(bridge);
    tokio::spawn(async move {
        if let Err(error) = axum::serve(listener, app).await {
            eprintln!("apple-music bridge: loopback server stopped: {error}");
        }
    });
    Ok(port)
}

async fn handle(State(bridge): State<Arc<Bridge>>, request: Request) -> Response {
    let method = request.method().clone();
    let path = request.uri().path().to_string();
    let Some(token) = stream_token(&path) else {
        return error_response(StatusCode::NOT_FOUND, "Not found.");
    };
    let Some(entry) = bridge.find_stream(&token) else {
        return error_response(StatusCode::NOT_FOUND, "This stream is no longer available.");
    };
    let guard = ActiveGuard::new(entry.clone());

    if method == Method::HEAD {
        return build_head(&request, &entry);
    }
    if method != Method::GET {
        return error_response(StatusCode::METHOD_NOT_ALLOWED, "Method not allowed.");
    }

    let total = entry.spec.total_bytes;
    let (status, start, end) = match requested_range(&request, total) {
        Ok(range) => range,
        Err(()) => return range_error(total),
    };
    let prepare_bridge = bridge.clone();
    let prepare_entry = entry.clone();
    let reader = match tokio::task::spawn_blocking(move || {
        range_reader(&prepare_bridge, &prepare_entry, start, end)
    })
    .await
    {
        Ok(Ok(reader)) => reader,
        Ok(Err(error)) => {
            return error_response(
                StatusCode::SERVICE_UNAVAILABLE,
                &format!("The Apple Music stream could not be opened: {error}"),
            );
        }
        Err(error) => {
            return error_response(
                StatusCode::INTERNAL_SERVER_ERROR,
                &format!("Could not prepare the Apple Music stream: {error}"),
            );
        }
    };

    let (sender, receiver) = mpsc::channel::<Result<Bytes, io::Error>>(8);
    let length = reader.length;
    let mut stream_reader = reader.reader;
    let spawned = std::thread::Builder::new()
        .name("apple-bridge-pcm".into())
        .spawn(move || {
            let _guard = guard;
            let mut buffer = vec![0u8; 64 * 1024];
            loop {
                match stream_reader.read(&mut buffer) {
                    Ok(0) => break,
                    Ok(count) => {
                        if sender
                            .blocking_send(Ok(Bytes::copy_from_slice(&buffer[..count])))
                            .is_err()
                        {
                            break;
                        }
                    }
                    Err(error) => {
                        let _ = sender.blocking_send(Err(error));
                        break;
                    }
                }
            }
        });
    if let Err(error) = spawned {
        return error_response(
            StatusCode::INTERNAL_SERVER_ERROR,
            &format!("Could not start the Apple Music stream: {error}"),
        );
    }

    let body = Body::from_stream(ReceiverStream::new(receiver));
    let mut builder = Response::builder()
        .status(StatusCode::from_u16(status).unwrap_or(StatusCode::OK))
        .header(header::CONTENT_TYPE, "audio/wav")
        .header(header::ACCEPT_RANGES, "bytes")
        .header(header::CACHE_CONTROL, "no-store")
        .header(header::CONTENT_LENGTH, length.to_string());
    if status == 206 {
        builder = builder.header(
            header::CONTENT_RANGE,
            format!("bytes {start}-{end}/{total}"),
        );
    }
    builder.body(body).unwrap_or_else(|_| {
        error_response(
            StatusCode::INTERNAL_SERVER_ERROR,
            "Could not build the Apple Music response.",
        )
    })
}

fn build_head(request: &Request, entry: &Arc<StreamEntry>) -> Response {
    let total = entry.spec.total_bytes;
    let (status, start, end) = match requested_range(request, total) {
        Ok(range) => range,
        Err(()) => return range_error(total),
    };
    let mut builder = Response::builder()
        .status(StatusCode::from_u16(status).unwrap_or(StatusCode::OK))
        .header(header::CONTENT_TYPE, "audio/wav")
        .header(header::ACCEPT_RANGES, "bytes")
        .header(header::CACHE_CONTROL, "no-store")
        .header(
            header::CONTENT_LENGTH,
            (end.saturating_sub(start) + 1).to_string(),
        );
    if status == 206 {
        builder = builder.header(
            header::CONTENT_RANGE,
            format!("bytes {start}-{end}/{total}"),
        );
    }
    builder
        .body(Body::empty())
        .unwrap_or_else(|_| Response::new(Body::empty()))
}

fn requested_range(request: &Request, total: u64) -> Result<(u16, u64, u64), ()> {
    if total == 0 {
        return Err(());
    }
    let Some(value) = request
        .headers()
        .get(header::RANGE)
        .and_then(|value| value.to_str().ok())
    else {
        return Ok((200, 0, total - 1));
    };
    match parse_range(value, total) {
        RangeDecision::Full => Ok((200, 0, total - 1)),
        RangeDecision::Partial(start, end) => Ok((206, start, end)),
        RangeDecision::Unsatisfiable => Err(()),
    }
}

fn range_error(total: u64) -> Response {
    let mut response = error_response(
        StatusCode::RANGE_NOT_SATISFIABLE,
        "Requested range not satisfiable.",
    );
    if let Ok(value) = format!("bytes */{total}").parse() {
        response.headers_mut().insert(header::CONTENT_RANGE, value);
    }
    response
}

struct PreparedReader {
    reader: WavRangeReader,
    length: usize,
}

fn range_reader(
    bridge: &Bridge,
    entry: &Arc<StreamEntry>,
    start: u64,
    end: u64,
) -> Result<PreparedReader, BridgeError> {
    let spec = &entry.spec;
    let header = wav_header(spec);
    let header_start = start.min(WAV_HEADER_LEN) as usize;
    let header_end = (end + 1).min(WAV_HEADER_LEN) as usize;
    let prefix = header[header_start..header_end].to_vec();

    let data_start = start.max(WAV_HEADER_LEN);
    let data_end = (end + 1).min(WAV_HEADER_LEN + spec.data_bytes);
    let pcm_remaining = data_end.saturating_sub(data_start);
    let pad_start = WAV_HEADER_LEN + spec.data_bytes;
    let pad_remaining = if end + 1 > pad_start { 1u8 } else { 0u8 };

    let source: Option<Box<dyn TrackSource>> = if pcm_remaining > 0 {
        let mut source: Box<dyn TrackSource> = match entry
            .initial
            .lock()
            .unwrap_or_else(|error| error.into_inner())
            .take()
        {
            Some(source) => source,
            None => Box::new(bridge.reopen_source(entry)?),
        };
        let data_offset = data_start - WAV_HEADER_LEN;
        let frame = data_offset / spec.frame_size;
        let inside_frame = (data_offset % spec.frame_size) as usize;
        if frame > 0 {
            let position =
                Duration::from_secs_f64(frame as f64 / f64::from(spec.quality.sample_rate));
            TrackSource::seek(source.as_mut(), position).map_err(|error| {
                BridgeError::StreamUnavailable(format!(
                    "Could not seek the Apple Music stream: {error}"
                ))
            })?;
        }
        skip_bytes(source.as_mut(), inside_frame).map_err(|error| {
            BridgeError::StreamUnavailable(format!(
                "Could not align the Apple Music stream: {error}"
            ))
        })?;
        Some(source)
    } else {
        None
    };

    let remaining = prefix.len() as u64 + pcm_remaining + u64::from(pad_remaining);
    let length = usize::try_from(remaining).unwrap_or(usize::MAX);
    Ok(PreparedReader {
        reader: WavRangeReader {
            prefix,
            prefix_pos: 0,
            entry: entry.clone(),
            source,
            pcm_remaining,
            pad_remaining,
        },
        length,
    })
}

fn skip_bytes(source: &mut dyn TrackSource, mut count: usize) -> Result<(), am_audio::EngineError> {
    let mut scratch = [0u8; 16];
    while count > 0 {
        let want = count.min(scratch.len());
        let read = TrackSource::read(source, &mut scratch[..want])?;
        if read == 0 {
            break;
        }
        count -= read;
    }
    Ok(())
}

struct WavRangeReader {
    prefix: Vec<u8>,
    prefix_pos: usize,
    entry: Arc<StreamEntry>,
    source: Option<Box<dyn TrackSource>>,
    pcm_remaining: u64,
    pad_remaining: u8,
}

impl Read for WavRangeReader {
    fn read(&mut self, mut out: &mut [u8]) -> io::Result<usize> {
        if out.is_empty() || self.entry.is_closed() {
            return Ok(0);
        }
        let mut written = 0usize;

        if self.prefix_pos < self.prefix.len() {
            let count = out.len().min(self.prefix.len() - self.prefix_pos);
            out[..count].copy_from_slice(&self.prefix[self.prefix_pos..self.prefix_pos + count]);
            self.prefix_pos += count;
            written += count;
            out = &mut out[count..];
        }

        if !out.is_empty() && self.pcm_remaining > 0 {
            let Some(source) = self.source.as_mut() else {
                return Ok(written);
            };
            let want = out
                .len()
                .min(usize::try_from(self.pcm_remaining).unwrap_or(usize::MAX));
            match TrackSource::read(source.as_mut(), &mut out[..want]) {
                Ok(0) => self.pcm_remaining = 0,
                Ok(count) => {
                    self.pcm_remaining -= count as u64;
                    written += count;
                    out = &mut out[count..];
                }
                Err(error) => return Err(io::Error::other(error.to_string())),
            }
        }

        if !out.is_empty() && self.pad_remaining > 0 {
            out[0] = 0;
            self.pad_remaining = 0;
            written += 1;
        }

        if written == 0 {
            Ok(0)
        } else {
            Ok(written)
        }
    }
}

struct ActiveGuard(Arc<StreamEntry>);

impl ActiveGuard {
    fn new(entry: Arc<StreamEntry>) -> Self {
        entry.active.fetch_add(1, Ordering::AcqRel);
        touch(&entry);
        Self(entry)
    }
}

impl Drop for ActiveGuard {
    fn drop(&mut self) {
        self.0.active.fetch_sub(1, Ordering::AcqRel);
        touch(&self.0);
    }
}

enum RangeDecision {
    Full,
    Partial(u64, u64),
    Unsatisfiable,
}

fn parse_range(value: &str, total: u64) -> RangeDecision {
    let Some(rest) = value.trim().strip_prefix("bytes=") else {
        return RangeDecision::Full;
    };
    if total == 0 || rest.contains(',') {
        return RangeDecision::Unsatisfiable;
    }
    let Some((left, right)) = rest.trim().split_once('-') else {
        return RangeDecision::Unsatisfiable;
    };
    let (start, end) = if left.is_empty() {
        let Ok(suffix) = right.trim().parse::<u64>() else {
            return RangeDecision::Unsatisfiable;
        };
        if suffix == 0 {
            return RangeDecision::Unsatisfiable;
        }
        (total.saturating_sub(suffix), total - 1)
    } else {
        let Ok(start) = left.trim().parse::<u64>() else {
            return RangeDecision::Unsatisfiable;
        };
        let end = if right.trim().is_empty() {
            total - 1
        } else {
            match right.trim().parse::<u64>() {
                Ok(end) => end.min(total - 1),
                Err(_) => return RangeDecision::Unsatisfiable,
            }
        };
        (start, end)
    };
    if start >= total || start > end {
        RangeDecision::Unsatisfiable
    } else {
        RangeDecision::Partial(start, end)
    }
}

fn stream_token(path: &str) -> Option<String> {
    let rest = path.strip_prefix("/s/")?;
    let (token, tail) = rest.split_once('/')?;
    if tail != "audio.wav" {
        return None;
    }
    if token.len() != 32 || !token.bytes().all(|byte| byte.is_ascii_hexdigit()) {
        return None;
    }
    Some(token.to_string())
}

fn touch(entry: &StreamEntry) {
    if let Ok(mut used) = entry.last_used.lock() {
        *used = Instant::now();
    }
}

fn error_response(status: StatusCode, message: &str) -> Response {
    let mut response = (status, message.to_string()).into_response();
    response.headers_mut().insert(
        header::CACHE_CONTROL,
        "no-store".parse().expect("static header"),
    );
    response
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::bridge::{stream_spec, StreamSpec};
    use am_core::{AudioFormat, ChannelLayout, Codec, SampleKind, SourceQuality};
    use std::sync::atomic::{AtomicBool, AtomicUsize};
    use std::sync::Mutex;
    use std::time::Instant;

    #[test]
    fn ranges_map_to_inclusive_byte_intervals() {
        assert!(matches!(
            parse_range("bytes=0-99", 100),
            RangeDecision::Partial(0, 99)
        ));
        assert!(matches!(
            parse_range("bytes=25-", 100),
            RangeDecision::Partial(25, 99)
        ));
        assert!(matches!(
            parse_range("bytes=-20", 100),
            RangeDecision::Partial(80, 99)
        ));
        assert!(matches!(
            parse_range("bytes=200-", 100),
            RangeDecision::Unsatisfiable
        ));
        assert!(matches!(
            parse_range("bytes=0-1,4-5", 100),
            RangeDecision::Unsatisfiable
        ));
        assert!(matches!(parse_range("items=0-1", 100), RangeDecision::Full));
    }

    #[test]
    fn only_the_full_capability_path_is_accepted() {
        let token = "a".repeat(32);
        assert_eq!(stream_token(&format!("/s/{token}/audio.wav")), Some(token));
        assert_eq!(stream_token("/s/short/audio.wav"), None);
        assert_eq!(stream_token("/other"), None);
    }

    #[tokio::test]
    async fn loopback_http_streams_complete_and_ranged_wav_with_pcm() {
        let directory = std::env::current_dir()
            .unwrap()
            .join("target")
            .join(format!("apple-bridge-{}", uuid::Uuid::new_v4()));
        std::fs::create_dir_all(&directory).unwrap();
        let bridge = Arc::new(Bridge::new(
            directory.clone(),
            tokio::runtime::Handle::current(),
        ));
        let quality =
            SourceQuality::new(Codec::Alac, SampleKind::S24, 48_000, ChannelLayout::Stereo);
        let duration = Duration::from_secs_f64(6.0 / 48_000.0);
        let spec = stream_spec("1", AudioFormat::HiRes, quality, duration).unwrap();
        let data: Vec<u8> = (0..spec.data_bytes)
            .map(|value| (value % 251) as u8)
            .collect();
        let full = {
            let mut bytes = wav_header(&spec).to_vec();
            bytes.extend_from_slice(&data);
            bytes
        };

        let full_token = uuid::Uuid::new_v4().simple().to_string();
        insert_fake_stream(&bridge, &full_token, &spec, quality, duration, data.clone());
        let request = Request::builder()
            .uri(format!("/s/{full_token}/audio.wav"))
            .body(Body::empty())
            .unwrap();
        let response = handle(State(bridge.clone()), request).await;
        assert_eq!(response.status(), StatusCode::OK);
        assert_eq!(
            response.headers()[header::CONTENT_LENGTH].to_str().unwrap(),
            spec.total_bytes.to_string()
        );
        let body = axum::body::to_bytes(response.into_body(), usize::MAX)
            .await
            .unwrap();
        assert_eq!(body.as_ref(), full.as_slice());

        let (start, end) = (50usize, 44usize + data.len() - 1);
        let range_token = uuid::Uuid::new_v4().simple().to_string();
        insert_fake_stream(&bridge, &range_token, &spec, quality, duration, data);
        let request = Request::builder()
            .uri(format!("/s/{range_token}/audio.wav"))
            .header(header::RANGE, format!("bytes={start}-{end}"))
            .body(Body::empty())
            .unwrap();
        let response = handle(State(bridge.clone()), request).await;
        assert_eq!(response.status(), StatusCode::PARTIAL_CONTENT);
        assert_eq!(
            response.headers()[header::CONTENT_RANGE].to_str().unwrap(),
            format!("bytes {start}-{end}/{}", spec.total_bytes)
        );
        let body = axum::body::to_bytes(response.into_body(), usize::MAX)
            .await
            .unwrap();
        assert_eq!(body.as_ref(), &full[start..=end]);
        let _ = std::fs::remove_dir_all(directory);
    }

    fn insert_fake_stream(
        bridge: &Bridge,
        token: &str,
        spec: &StreamSpec,
        quality: SourceQuality,
        duration: Duration,
        data: Vec<u8>,
    ) {
        let entry = Arc::new(StreamEntry {
            spec: spec.clone(),
            initial: Mutex::new(Some(Box::new(FakeSource {
                data,
                position: 0,
                quality,
                duration,
            }))),
            closed: AtomicBool::new(false),
            active: AtomicUsize::new(0),
            last_used: Mutex::new(Instant::now()),
        });
        bridge.insert_test_stream(token.to_string(), entry);
    }

    struct FakeSource {
        data: Vec<u8>,
        position: usize,
        quality: SourceQuality,
        duration: Duration,
    }

    impl TrackSource for FakeSource {
        fn describe(&self) -> String {
            "test PCM".into()
        }

        fn quality(&self) -> SourceQuality {
            self.quality
        }

        fn duration(&self) -> Option<Duration> {
            Some(self.duration)
        }

        fn read(&mut self, out: &mut [u8]) -> am_audio::Result<usize> {
            let count = out.len().min(self.data.len().saturating_sub(self.position));
            out[..count].copy_from_slice(&self.data[self.position..self.position + count]);
            self.position += count;
            Ok(count)
        }

        fn seek(&mut self, to: Duration) -> am_audio::Result<()> {
            let frame_bytes =
                self.quality.sample_kind.bytes() * usize::from(self.quality.channels.count());
            let frame = (to.as_secs_f64() * f64::from(self.quality.sample_rate)).round() as usize;
            self.position = (frame * frame_bytes).min(self.data.len());
            Ok(())
        }

        fn is_exhausted(&self) -> bool {
            self.position >= self.data.len()
        }
    }
}
