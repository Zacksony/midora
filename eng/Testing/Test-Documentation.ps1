#requires -Version 7.2
<#
.SYNOPSIS
只读核对工作树内的 Markdown 导航，不访问网络、不执行示例、不改变 Git 索引。
.DESCRIPTION
包含未忽略的新文档。-PassThru 返回文件、标题、链接位置和问题，便于离线复核。
-SelfTest 用内存样例自测，不读工作树。默认严格报告全部问题，包括历史产物。
不把私人草稿作为解析输入。按 Git 路径的实际拼写匹配，不靠本机文件系统忽略大小写。
#>
[CmdletBinding()]
param([switch]$PassThru, [switch]$SelfTest)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$utf = [Text.UTF8Encoding]::new($false, $true)
$ordinal = [StringComparer]::Ordinal
$files = [Collections.Generic.HashSet[string]]::new($ordinal)
$targets = [Collections.Generic.HashSet[string]]::new($ordinal)
$anchors = [Collections.Generic.Dictionary[string,object]]::new($ordinal)
$links = [Collections.Generic.List[object]]::new()
$issues = [Collections.Generic.List[object]]::new()
$outside = 0

# Windows 正常文件名不含换行；不访问被忽略的生成物。
if ($SelfTest) {
    $names = @('doc/中文 名.md', 'doc/main.md', 'img/logo.png')
} else {
    $names = git -C $root -c core.quotepath=false ls-files --cached --others --exclude-standard
    if ($LASTEXITCODE -ne 0) { throw 'git ls-files 失败。' }
}
foreach ($name in $names) {
    if ($name -match '^(dist|\.codex-tmp|\.tmp|misc/design-assets)/') { continue }
    if (!$SelfTest -and ![IO.File]::Exists((Join-Path $root $name))) { continue }
    [void]$files.Add($name)
    $p = $name
    while ($targets.Add($p) -and $p.Contains('/')) { $p = $p.Substring(0, $p.LastIndexOf('/')) }
}
[void]$targets.Add('.')

# 只对确实要读的文件检查父目录。链接中的路径只和 Git 名单比较，不直接打开。
function Get-TextPath([string]$name) {
    $file = Join-Path $root $name
    for ($p=$file; $p -and $p -ne $root; $p=[IO.Path]::GetDirectoryName($p)) {
        if ([IO.File]::GetAttributes($p) -band [IO.FileAttributes]::ReparsePoint) {
            throw "拒绝跟随文件或目录链接：$name"
        }
    }
    return $file
}

# 用 PowerShell 自带的 Markdown 解析器，避免把命令、围栏、行内代码解析成链接。
Add-Type -Path (Join-Path $PSHOME 'Markdig.Signed.dll')
$builder = [Markdig.MarkdownPipelineBuilder]::new()
$null = [Markdig.MarkdownExtensions]::UseAutoIdentifiers($builder, [Markdig.Extensions.AutoIdentifiers.AutoIdentifierOptions]::GitHub)
$null = [Markdig.MarkdownExtensions]::UsePipeTables($builder, $null)
$pipeline = $builder.Build()
function Report-Issue($origin, $line, $kind, $url) {
    $issues.Add([pscustomobject]@{ Source=$origin; Line=$line; Kind=$kind; Url=$url })
}
function Add-Link($origin, $line, $kind, $url, $at, $length) {
    if ($url -match '^(?:[a-zA-Z][a-zA-Z0-9+.-]*:|//)') { $script:outside++; return }
    $parts = $url -split '#', 2
    $part = [Uri]::UnescapeDataString(($parts[0] -split '\?', 2)[0])
    $fragment = if ($parts.Count -eq 2) { [Uri]::UnescapeDataString($parts[1]) } else { '' }
    $path = $origin
    if ($part.Length) {
        $dir = if ($part.StartsWith('/')) { $root } else { [IO.Path]::GetDirectoryName((Join-Path $root $origin)) }
        try {
            $absolute = [IO.Path]::GetFullPath($part.TrimStart('/'), $dir)
            $path = [IO.Path]::GetRelativePath($root, $absolute).Replace('\','/').TrimEnd('/')
        } catch {
            Report-Issue $origin $line '路径语法' $url
            return
        }
    }
    $links.Add([pscustomobject]@{
        Source=$origin; Line=$line; Type=$kind; Url=$url; Target=$path
        Fragment=$fragment; Start=$at; Length=$length
    })
}

function Read-Document([string]$name, [string]$body) {
    if ($body.StartsWith('version https://git-lfs.github.com/spec/')) {
        Report-Issue $name 1 '未展开的 LFS 文档' ''
        return
    }
    $tree = [Markdig.Markdown]::Parse($body, $pipeline)
    $ids = [Collections.Generic.HashSet[string]]::new($ordinal)
    $anchors.Add($name, $ids)
    foreach ($node in [Markdig.Syntax.MarkdownObjectExtensions]::Descendants($tree)) {
        if ($node -is [Markdig.Syntax.HeadingBlock]) {
            $attrs = [Markdig.Renderers.Html.HtmlAttributesExtensions]::TryGetAttributes($node)
            if ($attrs -and $attrs.Id) { [void]$ids.Add($attrs.Id) }
        } elseif ($node -is [Markdig.Syntax.Inlines.LinkInline]) {
            $span = $node.UrlSpan
            $kind = if ($node.IsImage) { 'image' } elseif ($node.Reference) { 'reference' } else { 'link' }
            Add-Link $name ($node.Line + 1) $kind $node.Url $span.Start $span.Length
        } elseif ($node -is [Markdig.Syntax.Inlines.HtmlInline] -or $node -is [Markdig.Syntax.HtmlBlock]) {
            $tag = $body.Substring($node.Span.Start, $node.Span.Length)
            foreach ($item in [regex]::Matches($tag, '(?i)\s(id|name|href|src)\s*=\s*(?:"([^"]+)"|''([^'']+)''|([^\s>]+))')) {
                $value = $item.Groups[2..4] | Where-Object Success | Select-Object -First 1
                if ($item.Groups[1].Value -in 'id','name') { [void]$ids.Add($value.Value) }
                else { Add-Link $name ($node.Line+1) 'html' $value.Value ($node.Span.Start+$value.Index) $value.Length }
            }
        }
    }
}

if ($SelfTest) {
    Read-Document 'doc/中文 名.md' @'
# 例 一
# 例 一
<a id="stable"></a>
[自身](#例-一)
'@
    Read-Document 'doc/main.md' @'
[引用][ref]
![图](../img/logo.png)
<a href="中文%20名.md#stable">定位</a>
[缺图](../img/ghost.png)
[错字](../img/Logo.png)
[失效](中文%20名.md#bad)
[超出](../../outside)
[外部](https://example.invalid/)
`[行内](bad.md)`

```
[围栏](bad.md)
```

[ref]: <中文 名.md#例-一-1>
'@
} else {
    foreach ($name in $files) {
        if ($name -notmatch '\.md$' -or $name -match '^misc/user/') { continue }
        Read-Document $name ([IO.File]::ReadAllText((Get-TextPath $name), $utf))
    }
}

$lineCounts = @{}
foreach ($item in $links) {
    $dest = $item.Target
    $problem = if (!$targets.Contains($dest)) {
        if ($dest -eq '..' -or $dest.StartsWith('../')) { '越界' }
        elseif ($targets -icontains $dest) { '大小写' }
        else { 'Git 范围内无此目标' }
    } elseif ($item.Fragment) {
        if ($files.Contains($dest) -and $item.Fragment -cmatch '^L(\d+)(?:-L?(\d+))?$' -and
                  [regex]::IsMatch($dest, '\.(md|cs|xaml|ps1|json|txt|props|csproj|proto|targets)$') -and $dest -notmatch '^misc/user/') {
            if (!$lineCounts.ContainsKey($dest)) {
                $lineCounts[$dest] = [Linq.Enumerable]::Count([IO.File]::ReadLines((Get-TextPath $dest), $utf))
            }
            if ([long]$Matches[1] -lt 1 -or [long]$Matches[1] -gt $lineCounts[$dest] -or
                ($Matches[2] -and ([long]$Matches[2] -lt [long]$Matches[1] -or [long]$Matches[2] -gt $lineCounts[$dest]))) { '行号' }
        } elseif ($anchors.ContainsKey($dest)) {
            if (!$anchors[$dest].Contains($item.Fragment)) { '锚点' }
        } else { '片段待核实' }
    }
    if ($problem) { Report-Issue $item.Source $item.Line $problem $item.Url }
}
if ($SelfTest) {
    if ($outside -ne 1 -or $links.Count -ne 8 -or
        ($links.Type -join ',') -cne 'link,reference,image,html,link,link,link,link' -or
        ($issues.Kind -join ',') -cne 'Git 范围内无此目标,大小写,锚点,越界') {
        throw "Markdown 样例与预期不同：$($links.Type) / $($issues.Kind)"
    }
    'Markdown self-test passed.'
    return
}
if ($PassThru) {
    return [pscustomobject]@{ Anchors=$anchors; Links=$links; Issues=$issues; External=$outside }
}
"Markdown=$($anchors.Count) Local=$($links.Count) External(not tested)=$outside Issues=$($issues.Count)"
foreach ($item in $issues) { '{0}:{1} [{2}] {3}' -f $item.Source,$item.Line,$item.Kind,$item.Url }
if ($issues.Count) { throw '存在需复核的引用，详情见上。' }
