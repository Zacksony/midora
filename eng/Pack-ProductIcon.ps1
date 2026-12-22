# Normalize only the alpha ringing in the original ICO when packaging it for
# Windows. No resampling, matte, recoloring or modification of the source asset.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Source,
    [Parameter(Mandatory)][string]$OutputFile
)
$ErrorActionPreference = 'Stop'
$inputBytes = [IO.File]::ReadAllBytes($Source)
$sha = [Security.Cryptography.SHA256]::Create()
try { $digest = [BitConverter]::ToString($sha.ComputeHash($inputBytes)).Replace('-', '') }
finally { $sha.Dispose() }
if ($digest -ne 'A3DB7A59C76B2CEA69C81D9FEA6020E4A3E3C3DB0C057F01A83C8DEFEB4FD04F') {
    # Future artwork may deliberately have internal transparency.
    [IO.File]::WriteAllBytes($OutputFile, $inputBytes)
    return
}
[void][Reflection.Assembly]::Load('PresentationCore, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35')
$stream = [IO.MemoryStream]::new()
$writer = [IO.BinaryWriter]::new($stream)
$count = [BitConverter]::ToUInt16($inputBytes, 4)
$writer.Write($inputBytes, 0, (6 + $count * 16))
for ($n = 0; $n -lt $count; ++$n) {
    $entry = 6 + 16 * $n
    $length = [BitConverter]::ToInt32($inputBytes, $entry + 8)
    $offset = [BitConverter]::ToInt32($inputBytes, $entry + 12)
    $png = [IO.MemoryStream]::new($inputBytes, $offset, $length, $false)
    $image = [Windows.Media.Imaging.PngBitmapDecoder]::new($png, 2, 1).Frames[0]
    $png.Dispose()
    $w = $image.PixelWidth
    $format = [Windows.Media.PixelFormats]::Bgra32
    $bitmap = [Windows.Media.Imaging.FormatConvertedBitmap]::new($image, $format, $null, 0)
    $bytes = [byte[]]::new($w * $w * 4)
    $bitmap.CopyPixels($bytes, $w * 4, 0)

    # A solid rounded rectangle has contiguous coverage on both axes. Fill
    # near-opaque dips between opaque pixels, remove isolated <=4/255 islands
    # behind a fully transparent gap; keep the transition itself byte-for-byte.
    foreach ($axis in 1, $w) {
        for ($i = 0; $i -lt $w; ++$i) {
            $start = 3 + 4 * $i * ($w / $axis)
            $step = 4 * $axis
            $lo = $start
            $hi = $start + ($w - 1) * $step
            while ($lo -le $hi -and $bytes[$lo] -ne 255) { $lo += $step }
            while ($hi -gt $lo -and $bytes[$hi] -ne 255) { $hi -= $step }
            if ($lo -gt $hi) { continue }
            for ($p = $lo; $p -le $hi; $p += $step) {
                if ($bytes[$p] -ge 249) { $bytes[$p] = 255 }
            }
            foreach ($direction in -1, 1) {
                $p = if ($direction -lt 0) { $lo } else { $hi }
                $gap = $false
                while ($p -ge $start -and $p -lt $start + $w * $step) {
                    if ($bytes[$p] -eq 0) { $gap = $true }
                    if ($gap -and $bytes[$p] -le 4) { $bytes[$p] = 0 }
                    $p += $direction * $step
                }
            }
        }
    }
    $result = [Windows.Media.Imaging.BitmapSource]::Create($w, $w, 96, 96, $format, $null, $bytes, $w * 4)
    $encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($result))
    $pos = $stream.Position
    $encoded = [IO.MemoryStream]::new()
    $encoder.Save($encoded)
    $writer.Write($encoded.ToArray())
    $encoded.Dispose()
    $end = $stream.Position
    $stream.Position = $entry + 8
    $writer.Write([int]($end - $pos))
    $writer.Write([int]$pos)
    $stream.Position = $end
}
[IO.File]::WriteAllBytes($OutputFile, $stream.ToArray())
$writer.Dispose()
