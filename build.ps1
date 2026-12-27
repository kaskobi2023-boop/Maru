param([switch]$Test, [string]$ReferencePath, [switch]$ProjectImagesOnly)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
$null = New-Item -ItemType Directory -Force -Path 'out'
$sources = @(Get-ChildItem -LiteralPath 'src' -Filter '*.cs' | ForEach-Object { $_.FullName })
$options = @('/nologo', '/codepage:65001', '/platform:x86', '/optimize+', '/warn:4', '/warnaserror+',
    '/win32icon:assets\Maru.ico', '/resource:assets\folder.png,folder', '/resource:assets\chatgpt.png,login',
    '/resource:assets\Regular.ttf,regular', '/resource:assets\Bold.ttf,bold',
    '/resource:assets\Pretendard-LICENSE.txt,font-license',
    '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll',
    '/r:System.Net.Http.dll', '/r:System.Web.dll', '/r:System.Web.Extensions.dll', '/r:System.Security.dll', '/r:System.ServiceProcess.dll',
    '/r:System.IO.Compression.dll', '/r:System.Xml.dll')
# Metadata is separate so enumerating tools never reads the reference bodies.
$null = New-Item -ItemType Directory -Force -Path '.build'
$catalog = @()
$topics = @()
$utf8 = New-Object System.Text.UTF8Encoding($false, $true)
$names = @('com-activex','dll-runtime','installer-repair','legacy-software','network-diagnostics',
    'odbc-repair','office-repair','pacs-emr','repair-verification','windows-repair')
foreach ($name in $names) {
    $base = "skills\$name"
    $entry = Get-Item -LiteralPath "$base\SKILL.md"
    $content = [IO.File]::ReadAllText($entry.FullName, $utf8)
    if ($content -cnotmatch '\A---\r?\nname: ([a-z-]+)\r?\ndescription: ([^\r\n\t]{2,128})\r?\n---\r?\n' -or $Matches[1] -cne $name) {
        throw "Check SKILL.md name and description in $base"
    }
    $catalog += $name + [char]9 + $Matches[2]
    $options += "/resource:$base\SKILL.md,skill.$name"
    $articles = @(Get-ChildItem -LiteralPath "$base\references" -File -Filter '*.md' | Sort-Object Name)
    if ($articles.Count -lt 5) { throw "Missing reference articles in $base" }
    $links = @([regex]::Matches($content, 'references/[a-z0-9-]+\.md') | ForEach-Object { $_.Value } | Sort-Object -Unique)
    if ($links.Count -ne $articles.Count) { throw "Stale or missing reference link in $base" }
    foreach ($doc in $articles) {
        $ref = 'references/' + $doc.Name
        if ($doc.Name -cnotmatch '^[a-z0-9][a-z0-9-]*\.md$' -or $links -cnotcontains $ref -or
            $doc.Length -gt 16384 -or ($doc.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Invalid reference $base/$ref" }
        $body = [IO.File]::ReadAllText($doc.FullName, $utf8)
        if ($body -cnotmatch '\A# ([^\t\r\n]{2,110})\r?\n(?:\r?\n)*\uac80\uc0c9\uc5b4\s*\u00b7 *([^\t\r\n]{2,420})\r?\n') {
            throw "Missing title or search terms in $base/$ref"
        }
        $topics += @($name, $ref, $Matches[1], $Matches[2]) -join [char]9
        $options += "/resource:$base\references\$($doc.Name),article.$name.$($doc.Name)"
    }
}
[IO.File]::WriteAllLines((Join-Path $PSScriptRoot '.build\skills.tsv'), [string[]]$catalog, $utf8)
[IO.File]::WriteAllLines((Join-Path $PSScriptRoot '.build\topics.tsv'), [string[]]$topics, $utf8)
$options += @('/resource:.build\skills.tsv,skill-index', '/resource:.build\topics.tsv,topic-index')
if ($ReferencePath) {
    $refs = (Resolve-Path -LiteralPath $ReferencePath).Path
    $options = @('/noconfig', '/nostdlib+', "/r:$refs\mscorlib.dll") + @(
        foreach ($option in $options) {
            if ($option.StartsWith('/r:')) { '/r:' + (Join-Path $refs $option.Substring(3)) }
            else { $option }
        }
    )
}
& $compiler @options /target:winexe /win32manifest:src\app.manifest /out:out\Maru.exe @sources
if ($LASTEXITCODE) { throw 'Maru build failed' }
if ($Test -or $ProjectImagesOnly) {
    $null = New-Item -ItemType Directory -Force -Path '.build'
    $testSources = @(Get-ChildItem -LiteralPath 'tests' -Filter '*.cs' | ForEach-Object { $_.FullName })
    & $compiler @options /target:exe /main:Maru.Checks /out:.build\Checks.exe @sources @testSources
    if ($LASTEXITCODE) { throw 'Test build failed' }
    if ($ProjectImagesOnly) { & .\.build\Checks.exe --project-images }
    else { & .\.build\Checks.exe }
    if ($LASTEXITCODE) { throw 'Checks failed' }
}
