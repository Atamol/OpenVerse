#requires -Version 7
param([Parameter(Mandatory)][string]$Program, [Parameter(Mandatory)][string]$Version, [Parameter(Mandatory)][string]$Out)

$ErrorActionPreference = "Stop"
$now = [DateTimeOffset]::UtcNow
$runnable = "OpenVerse.Api", "openverse", "openverse-command", "postinst", "prerm", "postrm"

function Read-Text($name) { (Get-Content (Join-Path $PSScriptRoot "deb/$name") -Raw).Replace("`r`n", "`n") }

function Add-Entry($tar, $path, [byte[]]$data) {
  $type = if ($null -eq $data) { "Directory" } else { "RegularFile" }
  $entry = [Formats.Tar.GnuTarEntry]::new($type, $path)
  $entry.ModificationTime = $now
  $entry.Mode = [Convert]::ToInt32($(if ($null -eq $data -or $runnable -contains (Split-Path $path -Leaf)) { "755" } else { "644" }), 8)
  ($entry.UserName, $entry.GroupName) = "root", "root"
  if ($null -ne $data) { $entry.DataStream = [IO.MemoryStream]::new($data) }
  $tar.WriteEntry($entry)
}

function New-Archive([Collections.Specialized.OrderedDictionary]$files) {
  $buffer = [IO.MemoryStream]::new()
  $zip = [IO.Compression.GZipStream]::new($buffer, [IO.Compression.CompressionLevel]::Optimal, $true)
  $tar = [Formats.Tar.TarWriter]::new($zip, [Formats.Tar.TarEntryFormat]::Gnu, $true)
  $made = [Collections.Generic.HashSet[string]]::new()
  foreach ($path in $files.Keys) {
    $parts = $path.Split("/")
    for ($i = 1; $i -lt $parts.Count; $i++) {
      $folder = ($parts[0..($i - 1)] -join "/") + "/"
      if ($made.Add($folder)) { Add-Entry $tar $folder $null }
    }
    Add-Entry $tar $path $files[$path]
  }
  $tar.Dispose()
  $zip.Dispose()
  , $buffer.ToArray()
}

$utf8 = [Text.Encoding]::UTF8
$data = [ordered]@{
  "./usr/bin/openverse" = $utf8.GetBytes((Read-Text "openverse"))
  "./usr/lib/systemd/system/openverse.service" = $utf8.GetBytes((Read-Text "openverse.service"))
}
$size = 0
foreach ($file in Get-ChildItem $Program -Recurse -File | Sort-Object FullName) {
  $path = $file.FullName.Substring((Get-Item $Program).FullName.TrimEnd("\", "/").Length + 1).Replace("\", "/")
  $data["./usr/lib/openverse/$path"] = [IO.File]::ReadAllBytes($file.FullName)
  $size += $file.Length
}

$control = (Read-Text "control").Replace("@VERSION@", $Version.Replace("-", "~")).Replace("@SIZE@", [string][math]::Ceiling($size / 1KB))
$scripts = [ordered]@{ "./control" = $utf8.GetBytes($control) }
foreach ($name in "postinst", "prerm", "postrm") { $scripts["./$name"] = $utf8.GetBytes((Read-Text $name)) }

$deb = [IO.File]::Create($Out)
$deb.Write($utf8.GetBytes("!<arch>`n"))
foreach ($part in @(
    @{ Name = "debian-binary"; Bytes = $utf8.GetBytes("2.0`n") },
    @{ Name = "control.tar.gz"; Bytes = New-Archive $scripts },
    @{ Name = "data.tar.gz"; Bytes = New-Archive $data })) {
  $header = "{0,-16}{1,-12}{2,-6}{3,-6}{4,-8}{5,-10}```n" -f $part.Name, $now.ToUnixTimeSeconds(), 0, 0, "100644", $part.Bytes.Length
  $deb.Write($utf8.GetBytes($header))
  $deb.Write($part.Bytes)
  if ($part.Bytes.Length % 2) { $deb.WriteByte(10) }
}
$deb.Dispose()
