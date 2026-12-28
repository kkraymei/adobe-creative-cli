# Premiere: empty project, imported clip gain and export checks

`adobe pr status` requires a running Premiere with a connected CEP extension. A state directory/lock access denial is reported as `retryReason=state-access-denied` and `delivered=false`; it is not evidence that Premiere is closed. Grant normal read/write access to the CLI's state directory via your usual permission workflow. Do not delete the lock or blindly replay a write already delivered to Premiere.

## Empty project without using the mouse

Run `adobe pr new-project C:\work\edit.prproj` first, then add `--apply`. Premiere must already be running, its session must have **no open project**, the parent directory must exist and the target must not exist. This command uses the host's [public newProject API](https://community.adobe.com/questions-729/api-for-video-to-xml-conversion-1401372), not a private project-file writer. It checks the active path and file after creation and never closes a project. If a session is open or cannot be confirmed empty, it refuses. It is not a headless renderer; a host that does not load CEP on its welcome screen cannot be initialized this way. `pr create` still creates a *sequence*.

## Gain on clips imported from FCP XML

`adobe pr volume A1 all -8` previews. `adobe pr volume A1 all -8 --apply` sets **absolute clip Level to −8 dB**, not a relative −8 dB gain adjustment to each clip. The host checks every selected clip before any write. An enabled animation switch without keys on an imported Level is distinct from a real keyframe. Real keys (even one), an unreadable key list or a zero original Level that could also denote a failed API read refuse the batch; nothing is flattened. For a confirmed empty key list, a changed Level is made static and read back. If a later write fails the host attempts to restore every touched Level and prior mode. If restoration cannot be verified the error identifies clips to inspect; do not replay a claimed write blindly. A power loss or host crash cannot be rolled back from inside the same host call. Test on a disposable project first.

## Verify output codecs, not only the file signature

`adobe pr export C:\work\out.mp4 C:\presets\export.epr --apply` returns completion evidence for the file; ISO-BMFF validation does **not** establish AAC or an MP4 major brand. To verify a delivery profile, run:

```powershell
adobe pr verify-export C:\work\out.mp4 --audio-codec aac --container mp4
```

This read-only offline command requires `ffprobe` on PATH; it reports codec names for all streams, the format and major brand. All audio streams must match the requested codec; no audio also fails the requirement. MOV is identified by its QuickTime brand; unknown brands are not silently accepted as MP4. A mismatch returns 3 with the evidence and issues. It does not re-encode, check visual quality, decode every frame, or prove loudness. Run without expectations to inspect a PCM intermediate.

Offline regression: `node test-pr-edit-actions.cjs`, `.\test-import-xml.ps1`, `.\test-pr-export-audit.ps1`, and `.\test-command-catalog.ps1`. Host-action mocks and synthetic AAC/PCM fixture checks are not live Premiere acceptance. For that, use an empty disposable project, FCP XML with known zero-key clips and a control clip with real keys; independently inspect the saved Level and probe a new export.

## Local preview, mix, and delivery backend (FFmpeg)

These commands do not start Premiere, use CEP, access Adobe's state mailbox, or edit any .prproj. They run FFmpeg and ffprobe already installed on PATH, with hidden processes and fixed arguments. A working FFmpeg build must include libx264, AAC, and loudnorm. The capability result reports executable presence; the operation validates the required functionality at execution.

```powershell
adobe pr capabilities
adobe commands --level headless
adobe pr --backend ffmpeg roughcut cuts.json preview.mp4
adobe pr --backend ffmpeg roughcut cuts.json preview.mp4 --apply
adobe pr mix-audio mix.json mixed.m4a --apply
adobe pr deliver delivery.json final.mp4 --apply
adobe pr verify-export final.mp4 --audio-codec aac --container mp4
```

For existing Premiere-native commands, use the same syntax as before, or specify --backend native. The default and --backend auto select the sole supported backend for that command. Explicitly selecting --backend ffmpeg for native export, fade, volume, import-xml, etc. is rejected, not downgraded. Native Premiere remains required to open and edit arbitrary projects, process Adobe-native effects, or render an EPR preset. These are separate workflows, not a replacement implementation of Premiere.

All three local write commands default to a read-only preview: parse the explicit JSON schema, probe and SHA-256 hash the source files, report tool versions and planId, write no output. Use --apply for processing. For a reproducible reviewed plan, pass --expect-plan PLAN_ID on the command with --apply; source/spec/target/rule/tool identity must still match. The sample-accurate AAC fix advances the render rule to pr-ffmpeg-2; previews from pr-ffmpeg-1 cannot be replayed. Generate a new preview and use its new planId. Flow also passes the planId from its immediate preview to its apply step. Flow maintains its normal approval and resume behavior. For actual execution in a separate background process, run the CLI from your preferred job runner; the built-in --async flag is not supported by these three operations. No active Adobe UI is required.

All FILE paths can be absolute or relative to the enclosing spec. Use existing local files and an existing output parent folder. No URLs, network-backed drives, reparse points, arbitrary FFmpeg filters or shell arguments are supported. Input extensions: MP4/MOV/M4V/M4A/WAV/FLAC/MP3. Each operation has a 16-clip/track limit; source durations must be probeable and at most 1 hour. First applicable audio/video streams are selected; delivery requires exactly one video stream. Inputs are held open, hashed again after processing, and never rewritten. Staging is under a unique local sibling directory; successful verification moves the new output into place without overwriting. Unsuccessful writes do not publish an output. Never place private specs or test media in the source repository.

### Roughcut: low-resolution hard-cut timeline

File cuts.json, e.g.:
```json
{
  "version": 1,
  "width": 640,
  "height": 360,
  "fps": 30,
  "clips": [
    {"file": "approved_clip_a.mp4", "in": 1.5, "duration": 3.0, "gainDb": -6},
    {"file": "approved_clip_b.mov", "in": 2, "duration": 4}
  ]
}
```

Only ordered hard cuts, contain-fit scale/pad, H.264 yuv420p, AAC 48kHz stereo and absolute clip gain relative to encoded audio. A missing audio stream receives silence. Each duration is rounded to the nearest output frame and the actual quantized values are returned in preview. Supported preview resolution: even dimensions 320–960 x 180–540; fps 24, 25 or 30; maximum 600 seconds. Output frame count and resolution, audio/video durations and full decoding are verified. This is a proxy-style preview for visual decisions, not a production renderer, loudness master, HDR/color-managed output, or arbitrary project approximation.

### Mix-audio: deliberate track timing and normalization

File mix.json:
```json
{
  "version": 1,
  "duration": 7,
  "targetLufs": -16,
  "peakDbtp": -1,
  "tracks": [
    {"file": "approved_audio.wav", "in": 0, "duration": 7, "at": 0, "gainDb": -4},
    {"file": "approved_voice.wav", "in": 1, "duration": 3, "at": 2, "gainDb": -2}
  ]
}
```

Track start at is a destination time in whole milliseconds; in and duration are source seconds. No implicit looping or user-media generation. Each source is trimmed, resampled and gain-adjusted; tracks are summed, padded to the declared duration, and normalized/true-peak limited by two-pass loudnorm (0.5 dB margin for AAC encoding). The presentation duration is quantized once to the nearest 48 kHz sample, exposed as audioTargetSamples in preview. Dynamic loudnorm may flush extra samples after a fractional-duration input; the second pass trims only the post-resampling tail to the planned sample count, resets timestamps, and independently verifies exact-length PCM both before and after normalization. A short normalized result fails, rather than adding hidden padding. AAC is encoded from that bounded PCM, with a 48 kHz movie timescale. The output must have the exact planned presentation sample count at timestamp zero, alongside a contiguous decoded audio-frame timeline. Only explicitly proven AAC final-frame padding (at most 1023 samples) is allowed; no real duration mismatch or interior timestamp gaps. Final output is .m4a AAC 48 kHz stereo. Defaults are -16 LUFS and -1 dBTP, allowed ranges [-24,-12] and [-6,-1]. The final encoded file is fully decoded and measured again: integrated loudness within ±1.5 LU and true peak at/below the requested ceiling. Silence/unmeasurable content, duration mismatch, or audio over the ceiling fails, without falsely reporting compliance. This loudness check does not grade the sound or replace listening.

### Deliver: keep existing H.264 video data, replace audio with a verified mix

File delivery.json:
```json
{
  "version": 1,
  "video": "already_rendered_native_intermediate.mov",
  "targetLufs": -16,
  "peakDbtp": -1,
  "tracks": [
    {"file": "approved_mix_source.wav", "in": 0, "duration": 7, "at": 0}
  ]
}
```

The H.264 source video determines the duration using duration_ts × time_base when available, not just rounded decimal metadata. Example: 4229 frames at 30000/1001 fps span 141.107633333… s; the nearest 48 kHz audio length is 6,773,166 samples (141.107625 s), not a false A/V mismatch. Explicitly include any desired original audio as a track; it is not implicitly mixed. It is re-encoded only on the audio side. Video packets are copied into MP4 and their SHA-256 stream hash must equal the source video-packet hash. MP4/M4A ISO BMFF box layout (moov before mdat / faststart), codecs, stream counts/durations, decoded integrity and final loudness/peak are checked. File metadata/chapters are not retained. This phase does not change a native timeline; render that timeline with native Premiere first when it contains native effects. The explicit verify-export command remains an independent metadata-only check.

Offline regression: test-pr-ffmpeg.ps1 with an existing CLI candidate; synthetic color blocks, decoded pixel order and deterministic non-musical noise. test-pr-aac-duration.ps1 covers the 4229-frame fractional timeline and true dynamic loudnorm, independent decoded sample checks, real short-source rejection, and optional old-version failure reproduction (-OldExe). Native CEP commands have their existing independent mock and integration tests; a real Premiere acceptance is still required for native projects.
