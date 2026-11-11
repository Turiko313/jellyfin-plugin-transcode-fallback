$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $projectPath = 'src/Jellyfin.Plugin.TranscodeFallback/Jellyfin.Plugin.TranscodeFallback.csproj'
    $metadata = Get-Content -LiteralPath 'meta.json' -Raw | ConvertFrom-Json
    $project = [xml](Get-Content -LiteralPath $projectPath -Raw)
    if ($project.Project.PropertyGroup.AssemblyVersion -ne $metadata.version) {
        throw 'La version de la DLL doit correspondre à meta.json.'
    }
    dotnet test tests/Jellyfin.Plugin.TranscodeFallback.Tests/Jellyfin.Plugin.TranscodeFallback.Tests.csproj --configuration Release
    if ($LASTEXITCODE -ne 0) { throw 'Tests en échec ; paquet non créé.' }
    $releaseVersion = ([version]$metadata.version).ToString(3)
    $packagePath = Join-Path $PSScriptRoot "artifacts/TranscodeFallback-$releaseVersion.zip"
    New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot 'artifacts') -Force | Out-Null
    Compress-Archive -LiteralPath 'src/Jellyfin.Plugin.TranscodeFallback/bin/Release/net10.0/Jellyfin.Plugin.TranscodeFallback.dll','meta.json' -DestinationPath $packagePath -Force
    $previousVersions = @()
    if (Test-Path -LiteralPath 'manifest.json') {
        $previous = Get-Content -LiteralPath 'manifest.json' -Raw | ConvertFrom-Json
        $previousVersions = @($previous | Where-Object { $_.guid -eq $metadata.guid } | ForEach-Object { $_.versions } | Where-Object { $_.version -ne $metadata.version })
    }
    $entry = [ordered]@{
        guid = $metadata.guid
        name = $metadata.name
        description = $metadata.description
        overview = $metadata.overview
        owner = $metadata.owner
        category = $metadata.category
        versions = @([ordered]@{
            version = $metadata.version
            changelog = $metadata.changelog
            targetAbi = $metadata.targetAbi
            sourceUrl = "https://github.com/Turiko313/jellyfin-plugin-transcode-fallback/releases/download/v$releaseVersion/TranscodeFallback-$releaseVersion.zip"
            checksum = (Get-FileHash -Algorithm MD5 -LiteralPath $packagePath).Hash.ToLowerInvariant()
            timestamp = $metadata.timestamp
        }) + $previousVersions
    }
    [IO.File]::WriteAllText((Join-Path $PSScriptRoot 'manifest.json'), (ConvertTo-Json -InputObject @($entry) -Depth 6) + [Environment]::NewLine, [Text.UTF8Encoding]::new($false))
    Write-Output "Paquet : $packagePath"
    Get-FileHash -Algorithm SHA256 -LiteralPath $packagePath
}
finally { Pop-Location }
