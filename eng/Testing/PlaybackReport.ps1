#requires -Version 7.2
# Data only; no archive extraction or code in the reports.
function Read-PlaybackReport([string]$Path) {
    $f=[IO.File]::OpenRead((Resolve-Path -LiteralPath $Path).Path)
    $data=$null
    try {
        if($Path.EndsWith('.gz',[StringComparison]::OrdinalIgnoreCase)){
            $data=[IO.Compression.GZipStream]::new($f,[IO.Compression.CompressionMode]::Decompress)
        }else{$data=$f}
        $reader=[IO.StreamReader]::new($data,[Text.UTF8Encoding]::new($false,$true))
        try {
            $buffer=[char[]]::new(16384)
            $text=[Text.StringBuilder]::new()
            while(($n=$reader.Read($buffer,0,$buffer.Length)) -gt 0){
                if($text.Length+$n -gt 64MB){throw "Oversized playback report: $path"}
                $null=$text.Append($buffer,0,$n)
            }
            return $text.ToString() | ConvertFrom-Json -AsHashtable -Depth 32
        }finally{$reader.Dispose()}
    }finally{ if($data){$data.Dispose()}; $f.Dispose() }
}
