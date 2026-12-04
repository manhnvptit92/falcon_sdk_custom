# FalconKit installer (Windows PowerShell 5.1+, no Python needed).
#   powershell -NoProfile -ExecutionPolicy Bypass -File install.ps1 -Project D:/UnityProject/MyGame [-Max] [-NoAdapters] [-Update]
# Copies Assets/Falcon, Assets/AppsFlyer, Assets/FalconKit (+ .meta, fixed GUIDs) and the Firebase / Play tgz into the project,
# adds the UPM dependencies + the OpenUPM scoped registry to Packages/manifest.json. Unity must NOT have the project open.
#   -Max      : mediation "MAX + AdMob" (Falcon checklist 33-39): AppLovin MAX 8.7.1 from AppLovin's UPM registry + its Google AdMob /
#               Ad Manager adapters; AdMob (GMA) stays for the collapsible banner. Removes AdMob mediation adapters (same networks twice).
#               Then KitSetup -mediation max -maxSdkKey ... (a new config picks MAX by itself when the plugin is there).
#   Mediation adapters are installed BY DEFAULT (+~45 MB APK), the 11 networks of the studio's list: BidMachine, DT Exchange, InMobi,
#               ironSource Ads, Liftoff Monetize, Meta, Mintegral, Moloco, Pangle, Unity Ads, Bigo. Without -Max as AdMob mediation
#               adapters (+ AppLovin as an AdMob network); with -Max as MAX adapters (Android only).
#   -NoAdapters : skip them (AdMob / MAX own demand only). -Adapters is still accepted and does nothing (old commands).
#   -Update   : overwrite existing kit folders (keeps AppsFlyerSettings.asset and the game's themed FalconPopupForceUpdate.prefab).
param(
    [Parameter(Mandatory = $true)][string]$Project,
    [switch]$NoAdapters,
    [switch]$Adapters,   # old flag, adapters are the default now
    [switch]$Max,
    [switch]$Update
)
$ErrorActionPreference = 'Stop'
$Kit = $PSScriptRoot
$Project = (Resolve-Path $Project).Path
$manifestPath = Join-Path $Project 'Packages/manifest.json'
if (!(Test-Path (Join-Path $Project 'Assets')) -or !(Test-Path $manifestPath)) { throw "Not a Unity project: $Project" }
$lock = Join-Path $Project 'Temp/UnityLockfile'
if (Test-Path $lock) {
    try { [IO.File]::Open($lock, 'Open', 'ReadWrite', 'None').Close() } catch { throw "Unity has $Project open - close it first." }
}

# ---- 1. Assets
foreach ($dir in 'Falcon', 'AppsFlyer', 'FalconKit') {
    $src = Join-Path $Kit "Assets/$dir"
    $dst = Join-Path $Project "Assets/$dir"
    if ((Test-Path $dst) -and -not $Update) { Write-Host "skip Assets/$dir (exists; -Update to overwrite)"; continue }
    $keep = @()
    if (Test-Path $dst) { $keep = @('AppsFlyerSettings.asset', 'AppsFlyerSettings.asset.meta', 'FalconPopupForceUpdate.prefab', 'FalconPopupForceUpdate.prefab.meta') }
    $rcArgs = @($src, $dst, '/E', '/NFL', '/NDL', '/NJH', '/NJS', '/NP')
    if ($keep.Count -gt 0) { $rcArgs += "/XF"; $rcArgs += $keep }
    & robocopy @rcArgs | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "robocopy failed for Assets/$dir ($LASTEXITCODE)" }
    $meta = Join-Path $Kit "Assets/$dir.meta"
    if (Test-Path $meta) { Copy-Item $meta (Join-Path $Project "Assets/$dir.meta") -Force }
    Write-Host "copied Assets/$dir"
}

# ---- 2. tgz packages
Get-ChildItem (Join-Path $Kit 'Packages') -Filter *.tgz | ForEach-Object {
    Copy-Item $_.FullName (Join-Path $Project "Packages/$($_.Name)") -Force
}

# ---- 3. manifest.json (rewritten with 2-space indent, dependencies sorted)
$deps = [ordered]@{
    'com.google.ads.mobile'                 = '11.5.0'
    'com.google.external-dependency-manager' = '1.2.189'
    'com.google.firebase.app'               = 'file:com.google.firebase.app-13.12.0.tgz'
    'com.google.firebase.analytics'         = 'file:com.google.firebase.analytics-13.12.0.tgz'
    'com.google.firebase.crashlytics'       = 'file:com.google.firebase.crashlytics-13.12.0.tgz'
    'com.google.firebase.messaging'         = 'file:com.google.firebase.messaging-13.12.0.tgz'
    'com.google.play.common'                = 'file:com.google.play.common-1.9.2.tgz'
    'com.google.play.core'                  = 'file:com.google.play.core-1.8.5.tgz'
    'com.google.play.review'                = 'file:com.google.play.review-1.8.3.tgz'
}
if ($Max) {
    # AppLovin MAX (versions = AppLovin's registry 2026-12-04; Android SDK 13.7.1, Falcon wants 13.0.0+)
    $deps['com.applovin.mediation.ads'] = '8.7.1'
    $deps['com.applovin.mediation.adapters.google.android'] = '25050000.0.0'
    $deps['com.applovin.mediation.adapters.googleadmanager.android'] = '25050000.0.0'
    if (-not $NoAdapters) {
        $deps['com.applovin.mediation.adapters.ironsource.android'] = '908000000.0.0'
        $deps['com.applovin.mediation.adapters.fyber.android'] = '8050100.0.0'          # DT Exchange (Falcon: 8.4.1+)
        $deps['com.applovin.mediation.adapters.inmobi.android'] = '11050100.0.0'
        $deps['com.applovin.mediation.adapters.vungle.android'] = '7080100.0.0'         # Liftoff Monetize
        $deps['com.applovin.mediation.adapters.facebook.android'] = '6220100.0.0'       # Meta (Falcon: 6.20+)
        $deps['com.applovin.mediation.adapters.mintegral.android'] = '17022100.0.0'
        $deps['com.applovin.mediation.adapters.bytedance.android'] = '804000600.0.0'    # Pangle
        $deps['com.applovin.mediation.adapters.unityads.android'] = '4220000.0.0'
        $deps['com.applovin.mediation.adapters.bidmachine.android'] = '3080001.0.0'
        $deps['com.applovin.mediation.adapters.moloco.android'] = '4150000.0.0'
        $deps['com.applovin.mediation.adapters.bigoads.android'] = '6020000.0.0'
    }
}
elseif (-not $NoAdapters) {
    $deps['com.google.ads.mobile.mediation.applovin'] = '8.7.7'
    $deps['com.google.ads.mobile.mediation.bidmachine'] = '1.5.3'
    $deps['com.google.ads.mobile.mediation.bigo'] = '3.1.0'
    $deps['com.google.ads.mobile.mediation.dtexchange'] = '3.7.0'
    $deps['com.google.ads.mobile.mediation.inmobi'] = '5.4.1'
    $deps['com.google.ads.mobile.mediation.ironsource'] = '4.9.0'
    $deps['com.google.ads.mobile.mediation.liftoffmonetize'] = '5.7.10'
    $deps['com.google.ads.mobile.mediation.metaaudiencenetwork'] = '3.20.1'
    $deps['com.google.ads.mobile.mediation.mintegral'] = '2.2.7'
    $deps['com.google.ads.mobile.mediation.moloco'] = '3.11.0'
    $deps['com.google.ads.mobile.mediation.pangle'] = '7.3.0'
    $deps['com.google.ads.mobile.mediation.unity'] = '3.22.0'
}

$manifest = Get-Content $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$current = [ordered]@{}
foreach ($p in $manifest.dependencies.PSObject.Properties) { $current[$p.Name] = $p.Value }
if ($Max) {
    foreach ($k in @($current.Keys | Where-Object { $_ -like 'com.google.ads.mobile.mediation.*' })) {
        $current.Remove($k); Write-Host "manifest - $k (MAX: the networks come through MAX adapters)"
    }
}
foreach ($k in $deps.Keys) {
    if (-not $current.Contains($k)) { $current[$k] = $deps[$k]; Write-Host "manifest + $k" }
    elseif ($Update -and $current[$k] -ne $deps[$k]) { Write-Host "manifest ~ $k $($current[$k]) -> $($deps[$k])"; $current[$k] = $deps[$k] }
}
if (-not $current.Contains('com.unity.nuget.newtonsoft-json')) { $current['com.unity.nuget.newtonsoft-json'] = '3.2.1'; Write-Host 'manifest + com.unity.nuget.newtonsoft-json' }
$sorted = New-Object PSObject
foreach ($k in ($current.Keys | Sort-Object)) { $sorted | Add-Member -NotePropertyName $k -NotePropertyValue $current[$k] }
$manifest.dependencies = $sorted

$scopes = @('com.google.ads.mobile', 'com.google.external-dependency-manager')
$registries = @()
if ($manifest.PSObject.Properties.Name -contains 'scopedRegistries') { $registries = @($manifest.scopedRegistries) }
$openupm = $registries | Where-Object { $_.url -eq 'https://package.openupm.com' } | Select-Object -First 1
if ($null -eq $openupm) {
    $openupm = [pscustomobject]@{ name = 'OpenUPM'; url = 'https://package.openupm.com'; scopes = $scopes }
    $registries += $openupm
    Write-Host 'manifest + OpenUPM registry'
} else {
    $have = @($openupm.scopes)
    foreach ($s in $scopes) { if ($have -notcontains $s) { $have += $s; Write-Host "manifest + scope $s" } }
    $openupm.scopes = $have
}
if ($Max) {
    $alScopes = @('com.applovin.mediation.ads', 'com.applovin.mediation.adapters', 'com.applovin.mediation.dsp')
    $applovin = $registries | Where-Object { $_.url -like 'https://unity.packages.applovin.com*' } | Select-Object -First 1
    if ($null -eq $applovin) {
        $registries += [pscustomobject]@{ name = 'AppLovin MAX Unity'; url = 'https://unity.packages.applovin.com/'; scopes = $alScopes }
        Write-Host 'manifest + AppLovin MAX registry'
    } else {
        $have = @($applovin.scopes)
        foreach ($s in $alScopes) { if ($have -notcontains $s) { $have += $s; Write-Host "manifest + scope $s" } }
        $applovin.scopes = $have
    }
}
if ($manifest.PSObject.Properties.Name -contains 'scopedRegistries') { $manifest.scopedRegistries = $registries }
else { $manifest | Add-Member -NotePropertyName 'scopedRegistries' -NotePropertyValue $registries }

function ConvertTo-UnityJson($o, [int]$indent) {
    if ($null -eq $o) { return 'null' }
    if ($o -is [string]) { return '"' + ($o.Replace('\', '\\').Replace('"', '\"')) + '"' }
    if ($o -is [bool]) { return $o.ToString().ToLowerInvariant() }
    if ($o -is [ValueType]) { return [string]::Format([Globalization.CultureInfo]::InvariantCulture, '{0}', $o) }
    $pad = '  ' * ($indent + 1); $end = '  ' * $indent
    if ($o -is [Collections.IList]) {
        if ($o.Count -eq 0) { return '[]' }
        $items = foreach ($x in $o) { $pad + (ConvertTo-UnityJson $x ($indent + 1)) }
        return "[`n" + ($items -join ",`n") + "`n$end]"
    }
    $props = foreach ($p in $o.PSObject.Properties) { $pad + '"' + $p.Name + '": ' + (ConvertTo-UnityJson $p.Value ($indent + 1)) }
    if (-not $props) { return '{}' }
    return "{`n" + (@($props) -join ",`n") + "`n$end}"
}
$text = (ConvertTo-UnityJson $manifest 0) + "`n"
[IO.File]::WriteAllText($manifestPath, $text, (New-Object Text.UTF8Encoding($false)))
Write-Host "wrote Packages/manifest.json"

# ---- 4. git LFS for the tgz (only when the project already uses LFS)
$ga = Join-Path $Project '.gitattributes'
if ((Test-Path $ga) -and ((Get-Content $ga -Raw) -match 'filter=lfs') -and -not ((Get-Content $ga -Raw) -match '\*\.tgz')) {
    Add-Content $ga "`n*.tgz filter=lfs diff=lfs merge=lfs -text"
    Write-Host '.gitattributes + *.tgz (LFS)'
}

# ---- 5. USE_APPSFLYER in ProjectSettings (Falcon's AppsFlyer bridge, and so the Falcon assembly, does not compile without it;
#         Unity cannot run KitSetup while scripts have compile errors, so the define is written here, before Unity opens the project)
$psPath = Join-Path $Project 'ProjectSettings/ProjectSettings.asset'
$lines = [Collections.Generic.List[string]]([IO.File]::ReadAllLines($psPath))
$i = $lines.FindIndex([Predicate[string]] { param($l) $l -match '^  scriptingDefineSymbols:' })
if ($i -lt 0) { Write-Warning 'scriptingDefineSymbols not found in ProjectSettings.asset - add USE_APPSFLYER by hand (Player > Scripting Define Symbols)' }
else {
    if ($lines[$i] -match '\{\}\s*$') { $lines[$i] = '  scriptingDefineSymbols:' }
    $j = $i + 1; $seen = @{}
    # Platform names can contain spaces (Unity 6: "Nintendo Switch:", "Nintendo Switch 2:"); (\w+) stopped the loop there, so
    # Standalone / iPhone further down were never seen and got a duplicate line inserted on top (RidePetHuntEggs 2026-12-04).
    while ($j -lt $lines.Count -and $lines[$j] -match '^    ([^:]+): ?(.*)$') {
        $platform = $Matches[1]; $value = $Matches[2]; $seen[$platform] = $true
        if (@('Android', 'iPhone', 'Standalone') -contains $platform -and ($value -split ';') -notcontains 'USE_APPSFLYER') {
            $lines[$j] = "    ${platform}: " + ($(if ($value) { "$value;USE_APPSFLYER" } else { 'USE_APPSFLYER' }))
            Write-Host "define USE_APPSFLYER + $platform"
        }
        $j++
    }
    foreach ($platform in 'Android', 'iPhone', 'Standalone') {
        if (-not $seen[$platform]) { $lines.Insert($i + 1, "    ${platform}: USE_APPSFLYER"); Write-Host "define USE_APPSFLYER + $platform" }
    }
    $nl = if ([IO.File]::ReadAllText($psPath).Contains("`r`n")) { "`r`n" } else { "`n" }
    [IO.File]::WriteAllText($psPath, ($lines -join $nl) + $nl, (New-Object Text.UTF8Encoding($false)))
}

# ---- 6. warnings: dummy / duplicate SDK assemblies (decompiled projects ship stubs with the same names)
$clash = Get-ChildItem (Join-Path $Project 'Assets') -Recurse -Include 'AppsFlyer*.dll', 'Firebase*.dll', 'GoogleMobileAds*.dll', 'Google.Play.*.dll', 'Google.MiniJson.dll', 'MaxSdk*.dll' -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -notmatch '\\Assets\\(Falcon|AppsFlyer|FalconKit)\\' }
foreach ($c in $clash) { Write-Warning "same assembly as a kit SDK, remove it (stub / old copy?): $($c.FullName)" }
$oldDirs = 'Assets/GoogleMobileAds', 'Assets/Firebase', 'Assets/ExternalDependencyManager', 'Assets/MaxSdk', 'Assets/PlayServicesResolver'
foreach ($d in $oldDirs) {
    $dir = Join-Path $Project $d
    if (-not (Test-Path $dir)) { continue }
    # The UPM plugins keep their settings in Assets: GMA Assets/GoogleMobileAds/Resources/GoogleMobileAdsSettings.asset, MAX
    # Assets/MaxSdk/Resources/AppLovinSettings.asset (SDK key). Keep those.
    $other = Get-ChildItem $dir -Recurse -File | Where-Object { $_.Extension -ne '.meta' -and $_.FullName -notmatch '\\Resources\\(GoogleMobileAdsSettings|AppLovinSettings)\.asset$' }
    if ((@('Assets/GoogleMobileAds', 'Assets/MaxSdk') -notcontains $d) -or $other) { Write-Warning "$d exists: an old .unitypackage copy of an SDK the kit installs through UPM - remove it (keep Resources/GoogleMobileAdsSettings.asset / AppLovinSettings.asset)" }
}

Write-Host ''
Write-Host 'Next (see CLAUDE.md of the kit): batch the project with -buildTarget Android and run'
Write-Host '  -executeMethod FalconKit.EditorTools.KitSetup.ApplyFromCommandLine        (no ids = Google TEST ads, fine to start)'
Write-Host 'Falcon ids later: same call + -admobAppId ca-app-pub-...~... -interstitial/-rewarded/-banner/-appOpen/-mrec ca-app-pub-.../...'
Write-Host 'AppsFlyer: Falcon''s dev key ships in the kit (AppsFlyerSettings.asset); -afDevKey <key> only to change it.'
if ($Max) { Write-Host 'MAX (-Max): + -mediation max -maxSdkKey <key> -maxInterstitial/-maxRewarded/-maxBanner/-maxMrec/-maxAppOpen <16 hex> [-maxTestDevices gaid,...]' }
Write-Host 'Then drop google-services.json into Assets/ and hook the Track.* calls (CLAUDE.md table).'
