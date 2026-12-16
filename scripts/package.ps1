param([string]$Tag)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location -LiteralPath $root
try {
    $project = [xml](Get-Content -LiteralPath App/App.csproj -Raw)
    $version = 'v' + $project.Project.PropertyGroup.Version
    if ($Tag -and $Tag -ne $version) { throw "Tag $Tag does not match app version $version" }
    $stage = New-Item -ItemType Directory -Force -Path artifacts/package
    $out = New-Item -ItemType Directory -Force -Path artifacts/release
    dotnet publish App -c Release -r win-x64 --self-contained false -p:DebugType=None -o $stage.FullName
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
    $exe = Join-Path $stage.FullName '净屿.exe'
    $guide = Join-Path $stage.FullName '使用说明.md'
    $profile = Join-Path $stage.FullName 'profiles.example.json'
    $manual = (Get-Content -LiteralPath docs/guide.md -Raw -Encoding UTF8).Replace('../profiles.example.json','profiles.example.json')
    $manual | Set-Content -LiteralPath $guide -Encoding UTF8
    Copy-Item -LiteralPath profiles.example.json -Destination $profile -Force
    $name = "CleanIsle-$version-win-x64.zip"
    $zip = Join-Path $out.FullName $name
    Compress-Archive -LiteralPath $exe,$guide,$profile -DestinationPath $zip -Force
    $sha = (Get-FileHash -Algorithm SHA256 -LiteralPath $zip).Hash.ToLowerInvariant()
    "$sha  $name" | Set-Content -LiteralPath "$zip.sha256" -Encoding ascii
    Write-Output "$name  $sha"
} finally { Pop-Location }
