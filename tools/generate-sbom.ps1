param(
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$Output
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$outputDir = Split-Path -Parent $Output
if ($outputDir -and -not (Test-Path $outputDir)) {
    New-Item -ItemType Directory -Force -Path $outputDir | Out-Null
}

$packages = New-Object System.Collections.Generic.List[object]
$relationships = New-Object System.Collections.Generic.List[object]
$tetherId = 'SPDXRef-Package-Tether'
$packages.Add([ordered]@{
    SPDXID = $tetherId
    name = 'Tether'
    versionInfo = $Version
    downloadLocation = 'https://github.com/ByteBasata/tether'
    filesAnalyzed = $false
    licenseConcluded = 'MIT'
    licenseDeclared = 'MIT'
    supplier = 'Organization: ByteBasata'
    primaryPackagePurpose = 'APPLICATION'
})
$relationships.Add([ordered]@{
    spdxElementId = 'SPDXRef-DOCUMENT'
    relationshipType = 'DESCRIBES'
    relatedSpdxElement = $tetherId
})

$seen = @{}
$lockFiles = @(
    Get-ChildItem -Path (Join-Path $root 'src') -Recurse -Filter 'packages.lock.json' -ErrorAction SilentlyContinue
    Get-ChildItem -Path (Join-Path $root 'tests') -Recurse -Filter 'packages.lock.json' -ErrorAction SilentlyContinue
)
foreach ($lockFile in $lockFiles) {
    $lock = Get-Content -Raw $lockFile.FullName | ConvertFrom-Json
    foreach ($tfm in $lock.dependencies.PSObject.Properties) {
        foreach ($dep in $tfm.Value.PSObject.Properties) {
            $name = $dep.Name
            $info = $dep.Value
            $resolved = $info.resolved
            if (-not $resolved) { continue }
            $key = "$name@$resolved"
            if ($seen.ContainsKey($key)) { continue }
            $seen[$key] = $true
            $id = 'SPDXRef-Package-NuGet-' + ($key -replace '[^A-Za-z0-9.-]', '-')
            $lowerName = $name.ToLowerInvariant()
            $lowerVersion = $resolved.ToLowerInvariant()
            $declared = if ($name -like 'NAudio*') { 'MIT' } else { 'NOASSERTION' }
            $packages.Add([ordered]@{
                SPDXID = $id
                name = $name
                versionInfo = $resolved
                downloadLocation = "https://api.nuget.org/v3-flatcontainer/$lowerName/$lowerVersion/$lowerName.$lowerVersion.nupkg"
                filesAnalyzed = $false
                licenseConcluded = 'NOASSERTION'
                licenseDeclared = $declared
                supplier = 'NOASSERTION'
                externalRefs = @([ordered]@{
                    referenceCategory = 'PACKAGE-MANAGER'
                    referenceType = 'purl'
                    referenceLocator = "pkg:nuget/$name@$resolved"
                })
            })
            $relationships.Add([ordered]@{
                spdxElementId = $tetherId
                relationshipType = 'DEPENDS_ON'
                relatedSpdxElement = $id
            })
        }
    }
}

$thirdParty = @(
    [ordered]@{
        SPDXID = 'SPDXRef-Package-ZXing'
        name = 'ZXing core'
        versionInfo = '3.5.3'
        downloadLocation = 'https://repo1.maven.org/maven2/com/google/zxing/core/3.5.3/core-3.5.3.jar'
        filesAnalyzed = $false
        licenseConcluded = 'Apache-2.0'
        licenseDeclared = 'Apache-2.0'
        supplier = 'Organization: ZXing authors'
    },
    [ordered]@{
        SPDXID = 'SPDXRef-Package-VB-CABLE'
        name = 'VB-CABLE Driver Pack'
        versionInfo = '43'
        downloadLocation = 'https://vb-audio.com/Cable/'
        filesAnalyzed = $false
        licenseConcluded = 'LicenseRef-VB-CABLE'
        licenseDeclared = 'LicenseRef-VB-CABLE'
        supplier = 'Person: Vincent Burel (VB-Audio)'
    },
    [ordered]@{
        SPDXID = 'SPDXRef-Package-Lucide'
        name = 'Lucide icons'
        versionInfo = 'NOASSERTION'
        downloadLocation = 'https://lucide.dev/'
        filesAnalyzed = $false
        licenseConcluded = 'ISC'
        licenseDeclared = 'ISC'
        supplier = 'NOASSERTION'
    },
    [ordered]@{
        SPDXID = 'SPDXRef-Package-Feather'
        name = 'Feather icons'
        versionInfo = 'NOASSERTION'
        downloadLocation = 'https://feathericons.com/'
        filesAnalyzed = $false
        licenseConcluded = 'MIT'
        licenseDeclared = 'MIT'
        supplier = 'Person: Cole Bemis'
    }
)
foreach ($pkg in $thirdParty) {
    $packages.Add($pkg)
    $relationships.Add([ordered]@{
        spdxElementId = $tetherId
        relationshipType = 'DEPENDS_ON'
        relatedSpdxElement = $pkg.SPDXID
    })
}

$document = [ordered]@{
    SPDXID = 'SPDXRef-DOCUMENT'
    spdxVersion = 'SPDX-2.3'
    dataLicense = 'CC0-1.0'
    name = "Tether $Version"
    documentNamespace = "https://github.com/ByteBasata/tether/sbom/$Version"
    creationInfo = [ordered]@{
        created = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ')
        creators = @('Tool: tether-generate-sbom')
    }
    packages = $packages
    relationships = $relationships
}

$json = $document | ConvertTo-Json -Depth 10
[IO.File]::WriteAllText($Output, $json, (New-Object System.Text.UTF8Encoding($false)))
Write-Host ("SPDX SBOM written: {0} ({1} packages)" -f $Output, $packages.Count)
