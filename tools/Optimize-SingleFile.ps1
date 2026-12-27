[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$InputPath,
    [string]$OutputPath = $InputPath
)

# Removes the embedded `MINIDUMP_EMBEDDED_AUXILIARY_PROVIDER` (mscordaccore crash-dump helper, ~1.29 MiB)
# RCDATA resource from the static singlefilehost PE, then re-appends the bundle immediately after the new
# PE image end and shifts all bundle header/entry offsets. Application icons (9 frames + group icon),
# manifest and version resources are preserved; normal execution never loads minidump DAC resources.

$ErrorActionPreference = 'Stop'

if (-not ('SteamRelinkResourceEditor' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class SteamRelinkResourceEditor
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr BeginUpdateResourceW(string pFileName, bool bDeleteExistingResources);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool UpdateResourceW(IntPtr hUpdate, IntPtr lpType, IntPtr lpName, ushort wLanguage, IntPtr lpData, uint cbData);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool EndUpdateResourceW(IntPtr hUpdate, bool fDiscard);
}
'@
}

function Read-SevenBitString([byte[]]$buf, [ref]$pos) {
    $count = 0; $shift = 0
    while ($true) {
        $b = $buf[$pos.Value]; $pos.Value++
        $count = $count -bor (($b -band 0x7F) -shl $shift)
        if (($b -band 0x80) -eq 0) { break }
        $shift += 7
    }
    $s = [Text.Encoding]::UTF8.GetString($buf, $pos.Value, $count)
    $pos.Value += $count
    return $s
}

$resolvedInput = (Resolve-Path -LiteralPath $InputPath).Path
$orig = [IO.File]::ReadAllBytes($resolvedInput)
$origLen = $orig.Length

$marker = [byte[]](0x8b,0x12,0x02,0xb9,0x6a,0x61,0x20,0x38,0x72,0x7b,0x93,0x02,0x14,0xd7,0xa0,0x32,0x13,0xf5,0xb9,0xe6,0xef,0xae,0x33,0x18,0xee,0x3b,0x2d,0xce,0x24,0xb3,0x6a,0xae)
$markerPos = -1
for ($i = 0; $i -lt $origLen - 40; $i++) {
    if ($orig[$i] -eq $marker[0] -and $orig[$i+1] -eq $marker[1] -and $orig[$i+2] -eq $marker[2] -and $orig[$i+3] -eq $marker[3]) {
        $match = $true
        for ($j = 4; $j -lt 32; $j++) { if ($orig[$i+$j] -ne $marker[$j]) { $match = $false; break } }
        if ($match) {
            $hdrCandidate = [BitConverter]::ToInt64($orig, $i - 8)
            if ($hdrCandidate -gt 1000000 -and $hdrCandidate -lt $origLen) { $markerPos = $i; break }
        }
    }
}
if ($markerPos -lt 0) { throw "Bundle marker not found; not a self-contained single-file executable?" }
$oldHeaderOff = [BitConverter]::ToInt64($orig, $markerPos - 8)

$pos = $oldHeaderOff
$major = [BitConverter]::ToUInt32($orig, $pos); $pos += 4
if ($major -ne 6) { throw "Unsupported bundle manifest version $major" }
$pos += 4 # minor
$count = [BitConverter]::ToInt32($orig, $pos); $pos += 4
[void](Read-SevenBitString $orig ([ref]$pos))
$depsOffPos = $pos
$depsOff = [BitConverter]::ToInt64($orig, $pos); $pos += 8
$pos += 8 # deps size
$rcOffPos = $pos
$rcOff = [BitConverter]::ToInt64($orig, $pos); $pos += 8
$pos += 8 # rc size
$pos += 8 # flags
$entryOffPos = New-Object 'System.Collections.Generic.List[int64]'
$oldOffsets = New-Object 'System.Collections.Generic.List[int64]'
$storedSizes = New-Object 'System.Collections.Generic.List[int64]'
$minOff = [Int64]::MaxValue
for ($i = 0; $i -lt $count; $i++) {
    $entryOffPos.Add($pos)
    $off = [BitConverter]::ToInt64($orig, $pos); $pos += 8
    $sz = [BitConverter]::ToInt64($orig, $pos); $pos += 8
    $comp = [BitConverter]::ToInt64($orig, $pos); $pos += 8
    $null = $orig[$pos]; $pos += 1
    [void](Read-SevenBitString $orig ([ref]$pos))
    $oldOffsets.Add($off)
    $storedSizes.Add($(if ($comp -gt 0) { $comp } else { $sz }))
    if ($off -lt $minOff) { $minOff = $off }
}

$tmpWork = Join-Path $env:TEMP ("sr-dac-strip-" + [guid]::NewGuid().ToString('N') + '.exe')
try {
    [IO.File]::WriteAllBytes($tmpWork, $orig)
    $h = [SteamRelinkResourceEditor]::BeginUpdateResourceW($tmpWork, $false)
    if ($h -eq [IntPtr]::Zero) { throw "BeginUpdateResource failed: $([Runtime.InteropServices.Marshal]::GetLastWin32Error())" }
    $namePtr = [Runtime.InteropServices.Marshal]::StringToHGlobalUni('MINIDUMP_EMBEDDED_AUXILIARY_PROVIDER')
    $updOk = [SteamRelinkResourceEditor]::UpdateResourceW($h, [IntPtr]10, $namePtr, 0, [IntPtr]::Zero, 0)
    [Runtime.InteropServices.Marshal]::FreeHGlobal($namePtr)
    if (-not $updOk) { [void][SteamRelinkResourceEditor]::EndUpdateResourceW($h, $true); throw "UpdateResource failed: $([Runtime.InteropServices.Marshal]::GetLastWin32Error())" }
    if (-not [SteamRelinkResourceEditor]::EndUpdateResourceW($h, $false)) { throw "EndUpdateResource failed: $([Runtime.InteropServices.Marshal]::GetLastWin32Error())" }

    $newPe = [IO.File]::ReadAllBytes($tmpWork)
    $newPeEnd = $newPe.Length
    $peOff = [BitConverter]::ToInt32($newPe, 0x3C)
    $nSec = [BitConverter]::ToUInt16($newPe, $peOff + 6)
    $optSize = [BitConverter]::ToUInt16($newPe, $peOff + 20)
    $secStart = $peOff + 24 + $optSize
    $maxEnd = 0L
    for ($i = 0; $i -lt $nSec; $i++) {
        $s = $secStart + 40 * $i
        $rptr = [BitConverter]::ToUInt32($newPe, $s + 20)
        $rsz = [BitConverter]::ToUInt32($newPe, $s + 16)
        if ($rptr + $rsz -gt $maxEnd) { $maxEnd = $rptr + $rsz }
    }
    if ($maxEnd -ne $newPeEnd) { throw "Resource API output has non-zero tail ($maxEnd vs $newPeEnd); refusing to compact." }
    if ($minOff -le $newPeEnd) { throw "Bundle data starts too close to PE sections ($minOff <= $newPeEnd); cannot compact safely." }

    $delta = $newPeEnd - $minOff
    $newHeaderOff = $oldHeaderOff + $delta
    $tailLen = $origLen - $minOff
    $out = New-Object byte[] ($newPeEnd + $tailLen)
    [Array]::Copy($newPe, 0, $out, 0, $newPeEnd)
    [Array]::Copy($orig, $minOff, $out, $newPeEnd, $tailLen)

    $msOut = [IO.MemoryStream]::new($out)
    $bw = [IO.BinaryWriter]::new($msOut)
    try {
        $msOut.Position = $markerPos - 8
        $bw.Write([Int64]$newHeaderOff)
        $msOut.Position = $depsOffPos + $delta
        $bw.Write([Int64]($depsOff + $delta))
        $msOut.Position = $rcOffPos + $delta
        $bw.Write([Int64]($rcOff + $delta))
        for ($i = 0; $i -lt $count; $i++) {
            $msOut.Position = $entryOffPos[$i] + $delta
            $bw.Write([Int64]($oldOffsets[$i] + $delta))
        }
        $bw.Flush()
    }
    finally {
        $bw.Dispose(); $msOut.Dispose()
    }

    # Self-verification on the rebuilt byte array before writing to destination
    if ([BitConverter]::ToInt64($out, $markerPos - 8) -ne $newHeaderOff) { throw "Post-build verification failed: marker header offset mismatch" }
    if ($out[$depsOff + $delta] -ne 0x7B -or $out[$rcOff + $delta] -ne 0x7B) { throw "Post-build verification failed: deps/runtimeconfig JSON offsets do not point to '{'" }
    for ($i = 0; $i -lt $count; $i++) {
        $o = $oldOffsets[$i] + $delta
        if ($o -lt $newPeEnd -or ($o + $storedSizes[$i]) -gt $newHeaderOff) { throw "Post-build verification failed: entry $i out of bounds" }
    }

    [IO.File]::WriteAllBytes($tmpWork, $out)
    $outPath = if ([IO.Path]::IsPathRooted($OutputPath)) { $OutputPath } else { Join-Path (Get-Location).Path $OutputPath }
    Copy-Item -LiteralPath $tmpWork -Destination $outPath -Force
    Write-Host ("[SteamRelink] Removed minidump DAC resource & compacted overlay: {0:N0} -> {1:N0} bytes (-{2:N0})" -f $origLen, $out.Length, (-$delta))
}
finally {
    Remove-Item -LiteralPath $tmpWork -Force -ErrorAction SilentlyContinue
}
