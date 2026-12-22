# Read-only verification. Run locally on the confirmed Cloud PC after installation.
# Does not launch/stop apps, touch clipboard contents, or change security policy.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$ExpectedExeSha256,
    [string]$ExpectedProductVersion = '0.9.2-clipboard.4'
)
$ErrorActionPreference = 'Stop'
if ($env:COMPUTERNAME -ine 'vortexwgsqhj') {
    throw 'This handoff is for vortexwgsqhj only. Stop and confirm the Cloud PC identity.'
}
if ($ExpectedExeSha256 -notmatch '^[a-fA-F0-9]{64}$') {
    throw 'Supply the OddSnap.exe SHA256 from the verified candidate manifest, not the installer hash.'
}
$apps = @(Get-Process -Name OddSnap -ErrorAction SilentlyContinue)
if ($apps.Count -ne 1) {
    throw "Expected exactly one running OddSnap process, found $($apps.Count). Open the installed candidate when convenient."
}
$path = $apps[0].Path
if ([string]::IsNullOrWhiteSpace($path)) { throw 'The running executable path is unavailable.' }
$info = (Get-Item -LiteralPath $path).VersionInfo
$hash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
if (-not $info.ProductVersion.StartsWith($ExpectedProductVersion + '+') -and
    $info.ProductVersion -ne $ExpectedProductVersion) {
    throw "Unexpected running version: $($info.ProductVersion) at $path"
}
if ($hash -ine $ExpectedExeSha256) { throw "Running executable hash does not match the candidate: $path" }
[pscustomobject]@{
    Computer = $env:COMPUTERNAME
    ProcessId = $apps[0].Id
    Executable = $path
    ProductVersion = $info.ProductVersion
    SHA256 = $hash
    Result = 'Candidate process verified; local paste test still required.'
}
