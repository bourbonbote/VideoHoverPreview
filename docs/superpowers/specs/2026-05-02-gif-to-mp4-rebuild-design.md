# VideoHoverPreview: MP4 Preview Rebuild

> Replace multi-frame JPG carousel with single MP4 preview clip.

## Goal

Replace 100 individual JPG frame extraction + canvas carousel with: extract N short MP4 clips (one per 15min of video duration), concatenate into single preview.mp4, serve as static `<video>` element on hover.

## Sampling

- N = ceil(duration_seconds / 900), min 1
- Each clip = 5 seconds
- Skip 5% start, 5% end
- Uniform distribution across effective range

## FFmpeg Pipeline

1. Extract N × 5s clips:
   `ffmpeg -ss {t} -t 5 -i "{video}" -vf "scale=480:-1" -an -c:v libx264 -preset ultrafast -crf 28 temp_{i}.mp4`
2. Concat with concat demuxer:
   `ffmpeg -f concat -safe 0 -i files.txt -c copy preview.mp4`

## Storage

- Path: `{StoragePath}/{internalId}/preview.mp4`
- meta.json: `{ clipCount, clipDuration: 5, width: 480, duration: total }`
- Served via existing junction at `/web/vhp-frames/`

## Frontend

- `<video autoplay loop muted playsinline>` on mouseenter
- Destroy on mouseleave
- Extract itemId from image URL `/Items/(\d+)/Images/`
- No canvas, no carousel, no progress bar
