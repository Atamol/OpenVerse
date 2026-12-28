#requires -Version 7
param([switch]$SkipInstaller)

$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

$rel = Join-Path $PSScriptRoot "release"
$linux = Join-Path $PSScriptRoot "installer/obj/linux"
$setup = Join-Path $PSScriptRoot "OpenVerse-Setup.exe"
$deb = Join-Path $PSScriptRoot "openverse_amd64.deb"
$version = ([xml](Get-Content "Directory.Build.props")).Project.PropertyGroup.Version
$packages = ((dotnet nuget locals global-packages --list) -replace '^[^:]+:\s*', '').Trim()

$built = Join-Path $PSScriptRoot "installer/obj/programs"
Remove-Item -Recurse -Force $rel, $linux, $built -ErrorAction SilentlyContinue

dotnet msbuild installer/release.proj -t:Restore -v:quiet
if ($LASTEXITCODE -ne 0) { throw "restore failed" }
dotnet msbuild installer/release.proj -t:Publish -m -v:quiet "-p:Out=$built"
if ($LASTEXITCODE -ne 0) { throw "publish failed" }

function Join-Programs($from, $to) {
  foreach ($program in Get-ChildItem $from -Directory) {
    foreach ($file in Get-ChildItem $program -Recurse -File) {
      $target = [IO.FileInfo](Join-Path $to $file.FullName.Substring($program.FullName.Length + 1))
      $keepLarger = $target.Exists -and $target.Length -ge $file.Length
      if ($keepLarger) { continue }
      $target.Directory.Create()
      [IO.File]::Move($file.FullName, $target.FullName, $true)
    }
  }
}

Join-Programs "$built/windows" $rel
Join-Programs "$built/linux" $linux

$lib = if ($env:OPENVERSE_ENGINE_DIR) { $env:OPENVERSE_ENGINE_DIR } else { Join-Path $PSScriptRoot "src/OpenVerse.Engine/lib" }
$ours = @("UnityEngine.CoreModule.dll", "OpenVerse.EngineHost.dll")
$deny = @("Assembly-CSharp.dll", "Assembly-CSharp-firstpass.dll", "card_master_full.csv.gz")
if (Test-Path $lib) { $deny += (Get-ChildItem $lib -Filter *.dll).Name }
$deny = $deny | Where-Object { $ours -notcontains $_ } | Select-Object -Unique

$keep = @("practice_info.json", "starter_decks.json", "deck_intro.json", "leader_skin_list.json")
$shim = Join-Path $PSScriptRoot "src/OpenVerse.UnityShim/bin/Release/net48/UnityEngine.CoreModule.dll"

function Add-Licenses($dir) {
  $licenses = Join-Path $dir "licenses"
  New-Item -ItemType Directory -Force $licenses | Out-Null
  Copy-Item THIRD-PARTY-NOTICES.txt $licenses
  $listed = (Get-Content THIRD-PARTY-NOTICES.txt -Raw) -split "[\s,]+"

  $shipped = foreach ($deps in Get-ChildItem $dir -Filter *.deps.json) {
    $libraries = (Get-Content $deps -Raw | ConvertFrom-Json -AsHashtable).libraries
    $libraries.Keys | Where-Object { $libraries[$_].type -ne "project" }
  }
  foreach ($library in $shipped | Sort-Object -Unique) {
    ($package, $packageVersion) = ($library -replace "^runtimepack\.").Split("/")
    $name = $package -replace "\.Runtime\.(win|linux)-x64$"
    if ($listed -notcontains $name) { throw "THIRD-PARTY-NOTICES.txt does not list $name" }
    $texts = Get-ChildItem "$packages/$package/$packageVersion" -Recurse -File |
      Where-Object BaseName -match "^(LICENSE|THIRD-?PARTY-?NOTICES)$"
    if ($texts) {
      New-Item -ItemType Directory -Force "$licenses/$name" | Out-Null
      $texts | Copy-Item -Destination "$licenses/$name"
    }
  }
}

function Complete-Folder($dir, $programs) {
  Get-ChildItem (Join-Path $dir "data") -File | Where-Object { $keep -notcontains $_.Name } | Remove-Item -Force
  Get-ChildItem $dir -File | Where-Object {
    $deny -contains $_.Name -or $_.Extension -eq ".pdb" -or $_.Name -like "appsettings*.json" -or
    $_.Name -eq "web.config" -or $_.Name -like "*.staticwebassets.endpoints.json"
  } | Remove-Item -Force

  $absent = @($programs; "stubs"; "data"; $ours) | Where-Object { -not (Test-Path (Join-Path $dir $_)) }
  if ($absent.Count) { throw "missing from the build: $($absent -join ', ')" }
  if ((Get-FileHash $shim).Hash -ne (Get-FileHash (Join-Path $dir "UnityEngine.CoreModule.dll")).Hash) {
    throw "UnityEngine.CoreModule.dll is not the shim built from src/OpenVerse.UnityShim"
  }
  $leaked = @(Get-ChildItem $dir -Recurse -File | Where-Object { $deny -contains $_.Name })
  if ($leaked.Count) { throw "not redistributable, refusing to ship: $($leaked.Name -join ', ')" }
  Add-Licenses $dir
}

Complete-Folder $rel "OpenVerse.exe", "OpenVerse.Api.exe", "openverse-decker.exe"
Complete-Folder $linux "OpenVerse.Api", "openverse-command"

$mb = { param($path) [math]::Round((Get-ChildItem $path -Recurse -File | Measure-Object Length -Sum).Sum / 1MB, 1) }
Write-Host "release ready:   $rel  ($(& $mb $rel) MB, $version)"
if ($SkipInstaller) { return }

$iscc = Get-ChildItem (Join-Path $packages "tools.innosetup") -Recurse -Filter ISCC.exe | Select-Object -Last 1
& $iscc.FullName /Qp "/DVersion=$version" "/DRelease=$rel" "/O$PSScriptRoot" installer/openverse.iss
if ($LASTEXITCODE -ne 0) { throw "the installer did not compile" }
Write-Host "installer ready: $setup  ($(& $mb $setup) MB)"

& installer/build-deb.ps1 -Program $linux -Version $version -Out $deb
Write-Host "package ready:   $deb  ($(& $mb $deb) MB)"
