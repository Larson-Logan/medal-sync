# Synthetic tests only: fake payloads, fake process/status probes, private temp root.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../..'))
$module = Import-Module (Join-Path $repo 'scripts/storage/medal-sync/MedalSync.Update.psm1') -Force -PassThru
$scratch = Join-Path ([IO.Path]::GetTempPath()) ('medal-release-test-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $scratch
$script:passed = 0
function Assert-True($Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Test-Case([string]$Name, [scriptblock]$Action) { & $Action; $script:passed++; Write-Output "PASS: $Name" }
function Refuses([scriptblock]$Action, [string]$Pattern) {
    try { & $Action; throw 'Expected refusal did not occur.' } catch { if ($_.Exception.Message -notlike $Pattern) { throw } }
}
function New-Package([string]$Name = 'valid') {
    $payload = Join-Path $scratch $Name
    $null = New-Item -ItemType Directory -Path $payload
    foreach ($name in Get-MedalPayloadNames) { Set-Content -LiteralPath (Join-Path $payload $name) -Value '0.2.0' -NoNewline }
    $manifest = @{ format=1; version='0.2.0'; runtime='win-x64'; files=@(Get-MedalPayloadNames | ForEach-Object {
        @{ name=$_; sha256=(Get-FileHash -LiteralPath (Join-Path $payload $_)).Hash.ToLowerInvariant() }
    }) }
    $manifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $payload 'release.json')
    return @{ path=$payload; manifest=$manifest }
}
function Zip-Package($Package, [string]$Name) {
    $zip = Join-Path $scratch "$Name.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($Package.path, $zip)
    return @{ path=$zip; hash=(Get-FileHash -LiteralPath $zip).Hash }
}
function New-Install([string]$Name) {
    $root = Join-Path $scratch $Name
    $null = New-Item -ItemType Directory -Path (Join-Path $root 'bin')
    foreach ($name in Get-MedalPayloadNames) { Set-Content -LiteralPath (Join-Path $root "bin/$name") -Value '0.1.0' -NoNewline }
    foreach ($name in @('config.json', 'device.json')) { Set-Content -LiteralPath (Join-Path $root $name) -Value '{"sentinel":"preserve"}' -NoNewline }
    return $root
}
# A real CLI is a separate process, so it sees this script's own lock as held. Probe from another thread to match.
Add-Type -TypeDefinition @'
using System.Threading;
public static class MedalTestMutex
{
    public static bool HeldElsewhere(string name)
    {
        bool held = false;
        var probe = new Thread(() =>
        {
            using var mutex = new Mutex(false, name);
            try { if (mutex.WaitOne(0)) mutex.ReleaseMutex(); else held = true; }
            catch (AbandonedMutexException) { mutex.ReleaseMutex(); }
        });
        probe.Start();
        probe.Join();
        return held;
    }

    public static bool Exists(string name)
    {
        if (!Mutex.TryOpenExisting(name, out var mutex)) return false;
        mutex.Dispose();
        return true;
    }

    /// <summary>Holds the lock on another thread, as a running supervisor would, until the returned event is set.</summary>
    public static ManualResetEvent HoldElsewhere(string name)
    {
        var release = new ManualResetEvent(false);
        var taken = new ManualResetEvent(false);
        new Thread(() =>
        {
            using var mutex = new Mutex(false, name);
            mutex.WaitOne();
            taken.Set();
            release.WaitOne();
            mutex.ReleaseMutex();
        }) { IsBackground = true }.Start();
        taken.WaitOne();
        return release;
    }
}
'@
try {
    Test-Case 'Cached Inno Setup installer must match its pin and have a valid signature' {
        $fakeRepo = Join-Path $scratch 'compiler-cache'
        $scriptFolder = Join-Path $fakeRepo 'scripts'
        $pinFolder = Join-Path $fakeRepo 'installer/windows'
        $buildTools = Join-Path $fakeRepo '.validation/build-tools'
        $null = New-Item -ItemType Directory -Path $scriptFolder, $pinFolder, $buildTools
        $toolchain = Join-Path $scriptFolder 'setup-installer-toolchain.ps1'
        Copy-Item -LiteralPath (Join-Path $repo 'scripts/setup-installer-toolchain.ps1') -Destination $toolchain
        $download = Join-Path $buildTools 'innosetup-1.0.0.exe'
        $compiler = Join-Path $buildTools 'inno-1.0.0/ISCC.exe'
        Set-Content -LiteralPath $download -Value 'synthetic installer' -NoNewline
        @{ version = '1.0.0'; sha256 = (Get-FileHash -LiteralPath $download).Hash; url = 'https://example.invalid/inno' } |
            ConvertTo-Json | Set-Content -LiteralPath (Join-Path $pinFolder 'toolchain.json')

        function Invoke-WebRequest { throw 'Unexpected download on a cache hit.' }
        function Get-AuthenticodeSignature([string]$LiteralPath) {
            Assert-True ($LiteralPath -eq $download) 'Signature check used the wrong file.'
            return @{ Status = $signatureStatus }
        }
        function Start-Process {
            param([string]$FilePath, [string[]]$ArgumentList, [string]$WindowStyle, [switch]$Wait, [switch]$PassThru)
            Assert-True ($FilePath -eq $download) 'Unexpected installer execution.'
            $null = New-Item -ItemType File -Path $compiler -Force
            return @{ ExitCode = 0 }
        }

        Set-Content -LiteralPath $download -Value 'corrupt installer' -NoNewline
        $signatureStatus = 'Valid'
        Refuses { & $toolchain } '*SHA-256 mismatch*'
        Assert-True (-not (Test-Path -LiteralPath $compiler)) 'The corrupt installer was executed.'
        Set-Content -LiteralPath $download -Value 'synthetic installer' -NoNewline
        $signatureStatus = 'NotSigned'
        Refuses { & $toolchain } '*no valid Authenticode signature*'
        Assert-True (-not (Test-Path -LiteralPath $compiler)) 'The unsigned installer was executed.'
        $signatureStatus = 'Valid'
        Assert-True ((& $toolchain) -eq $compiler) 'The verified installer did not provide the expected compiler.'

        Remove-Item -LiteralPath $download, $compiler
        function Invoke-WebRequest {
            param([string]$Uri, [string]$OutFile, [int]$TimeoutSec)
            Set-Content -LiteralPath $OutFile -Value 'interrupted installer' -NoNewline
            throw 'Synthetic interruption'
        }
        Refuses { & $toolchain } '*Synthetic interruption*'
        Assert-True (-not (Test-Path -LiteralPath $download)) 'An interrupted download was published into the cache.'
        Assert-True (-not (Get-ChildItem -LiteralPath $buildTools -Force -Filter '*.exe')) 'A partial download was left behind.'
    }

    # These module-local probes prevent any live process or library access. Isolated lock names keep
    # the tests away from a real Medal Sync on this PC; the fake CLI follows the real CLI's lock rules.
    & $module {
        $id = [guid]::NewGuid().ToString('N')
        $script:SetupMutexName = "Local\MedalSync.Test.Setup.$id"
        $script:InstanceMutexName = "Local\MedalSync.Test.Instance.$id"
        $script:StatusViewMutexName = "Local\MedalSync.Test.StatusView.$id"
        function script:Get-Process { return $null }
        function script:Restore-MedalStartup { $script:StartupRestored = $true }
        $script:TestJournal = '{"state":"CLEAN","owner":null,"sessionId":null}'
        $script:TestSmokeFailure = $false
        $script:TestCommands = [Collections.Generic.List[string]]::new()
        function script:Invoke-MedalProcess([string]$Path, [string[]]$Arguments) {
            $command = if ($Arguments[0] -ceq 'setup') { "setup $($Arguments[1])" } else { $Arguments[0] }
            $script:TestCommands.Add($command)
            # CommandRunner.Dispatch: only version, setup check and diagnostics run while setup is open.
            if ($command -cnotin @('version', 'setup check', 'diagnostics') -and [MedalTestMutex]::Exists($script:SetupMutexName)) {
                return [pscustomobject]@{ ExitCode=1; Output=@() }
            }
            switch ($command) {
                'version' {
                    $version = Get-Content -LiteralPath $Path -Raw
                    if ($script:TestSmokeFailure -and $version -eq '0.2.0') { throw 'Synthetic smoke failure.' }
                    return [pscustomobject]@{ ExitCode=0; Output=@("medal-sync $version; synthetic") }
                }
                'setup check' {
                    if ($Arguments.Count -ne 4 -or $Arguments[2] -cne '--state-root') { return [pscustomobject]@{ ExitCode=2; Output=@() } }
                    $root = $Arguments[3]
                    $journal = $script:TestJournal | ConvertFrom-Json
                    # SetupMaintenance.RequireReady with SessionCommands.AnotherInstanceRunning.
                    $message = if ([MedalTestMutex]::HeldElsewhere($script:InstanceMutexName)) { 'Quit Medal normally and wait for Ready (synthetic supervisor).' }
                        elseif (@(Get-ChildItem -LiteralPath (Join-Path $root 'sessions') -Filter '*.json' -ErrorAction SilentlyContinue).Count -gt 0) { 'An unfinished local session is retained (synthetic).' }
                        elseif ($journal.state -cne 'CLEAN' -or $null -ne $journal.owner -or $null -ne $journal.sessionId) { 'The shared library is not Ready (synthetic).' }
                        else { $null }
                    if ($message) { return [pscustomobject]@{ ExitCode=1; Output=@($message) } }
                    return [pscustomobject]@{ ExitCode=0; Output=@('Ready for program installation.') }
                }
                default { return [pscustomobject]@{ ExitCode=2; Output=@() } }
            }
        }
    }
    # Every operation runs while holding the setup lock, as update-medal-sync.ps1 -Apply does.
    Enter-MedalMaintenance
    $package = New-Package
    $zip = Zip-Package $package 'valid'
    Test-Case 'Normalize bare release versions to exact stable GitHub tags' {
        & $module {
            function script:Invoke-RestMethod {
                param($Uri, $Headers, $TimeoutSec)
                if ($Uri -cne 'https://api.github.com/repos/Larson-Logan/medal-sync/releases/tags/v0.2.0') { throw 'Unexpected release endpoint.' }
                return @{ draft=$false; prerelease=$false; tag_name='v0.2.0'; assets=@(@{
                    name='medal-sync-0.2.0-win-x64.zip'; digest=('sha256:' + ('a' * 64)); size=1024
                    browser_download_url='https://github.com/Larson-Logan/medal-sync/releases/download/v0.2.0/medal-sync-0.2.0-win-x64.zip'
                }) }
            }
        }
        try {
            foreach ($tag in @('0.2.0','v0.2.0')) { Assert-True ((Get-MedalRelease $tag).Version -eq '0.2.0') 'Wrong release version.' }
        } finally { & $module { Remove-Item Function:script:Invoke-RestMethod } }
    }
    Test-Case 'Build version adds the hotfix counter to VersionPrefix' {
        $props = Join-Path $scratch 'props'
        $null = New-Item -ItemType Directory -Path $props
        @'
<Project>
  <PropertyGroup>
    <VersionPrefix>1.4.2</VersionPrefix>
    <VersionPrefix Condition="'$(MedalVersionPrefix)' != ''">$(MedalVersionPrefix)</VersionPrefix>
    <MedalReleaseRevision Condition="'$(MedalReleaseRevision)' == ''">00</MedalReleaseRevision>
  </PropertyGroup>
</Project>
'@ | Set-Content -LiteralPath (Join-Path $props 'Directory.Build.props')
        $saved = $env:MedalReleaseRevision
        # A release validation run sets MedalVersionPrefix, and a beta also
        # MedalPrerelease, for the whole job; this test is about local builds.
        $savedPrerelease = $env:MedalPrerelease
        $savedPrefix = $env:MedalVersionPrefix
        try {
            $env:MedalReleaseRevision = $null
            $env:MedalPrerelease = $null
            $env:MedalVersionPrefix = $null
            Assert-True ((Get-MedalBuildVersion $props) -ceq '1.4.2.00') 'Local builds must use counter 00.'
            $env:MedalReleaseRevision = '07'
            Assert-True ((Get-MedalBuildVersion $props) -ceq '1.4.2.07') 'Release builds must use the workflow counter.'
            # The one-time three-part bridge release (v1.3.0) is no longer buildable.
            foreach ($revision in @('7', 'none')) {
                $env:MedalReleaseRevision = $revision
                Refuses { Get-MedalBuildVersion $props } '*two or more digits*'
            }
            # The release workflow passes the version prefix it planned, which a beta can raise.
            $env:MedalReleaseRevision = '00'
            $env:MedalVersionPrefix = '1.5.0'
            Assert-True ((Get-MedalBuildVersion $props) -ceq '1.5.0.00') 'Release builds must use the planned version prefix.'
            foreach ($prefix in @('1.5', '1.5.0.0', '01.5.0', 'v1.5.0')) {
                $env:MedalVersionPrefix = $prefix
                Refuses { Get-MedalBuildVersion $props } '*MAJOR.MINOR.PATCH*'
            }
        } finally { $env:MedalReleaseRevision = $saved; $env:MedalPrerelease = $savedPrerelease; $env:MedalVersionPrefix = $savedPrefix }
    }
    Test-Case 'Beta builds add the prerelease label to the release they lead up to' {
        $props = Join-Path $scratch 'beta-props'
        $null = New-Item -ItemType Directory -Path $props
        '<Project><PropertyGroup><VersionPrefix>1.4.2</VersionPrefix><MedalReleaseRevision>00</MedalReleaseRevision></PropertyGroup></Project>' |
            Set-Content -LiteralPath (Join-Path $props 'Directory.Build.props')
        $savedRevision = $env:MedalReleaseRevision
        $savedPrerelease = $env:MedalPrerelease
        $savedPrefix = $env:MedalVersionPrefix
        try {
            $env:MedalVersionPrefix = $null
            $env:MedalReleaseRevision = '03'
            $env:MedalPrerelease = 'beta.12'
            Assert-True ((Get-MedalBuildVersion $props) -ceq '1.4.2.03-beta.12') 'Beta builds must append the label.'
            foreach ($label in @('beta.0', 'beta', 'rc.1', 'beta.01', 'Beta.1')) {
                $env:MedalPrerelease = $label
                Refuses { Get-MedalBuildVersion $props } '*must be beta.N*'
            }
            $env:MedalPrerelease = 'beta.1'
            $env:MedalReleaseRevision = 'none'
            Refuses { Get-MedalBuildVersion $props } '*two or more digits*'
        } finally { $env:MedalReleaseRevision = $savedRevision; $env:MedalPrerelease = $savedPrerelease; $env:MedalVersionPrefix = $savedPrefix }
        foreach ($value in @('1.0.0', '1.0.0.01', '1.0.0.01-beta.1', '1.0.0.100-beta.20')) { Assert-MedalBuildVersion $value }
        foreach ($value in @('1.0.0-beta.1', '1.0.0.01-beta.0', '1.0.0.01-rc.1', '1.0.0.1-beta.1', 'v1.0.0.01-beta.1')) { Refuses { Assert-MedalBuildVersion $value } '*version*' }
        # The portable updater stays stable-only.
        Refuses { Assert-MedalVersion '1.0.0.01-beta.1' } '*stable version*'
    }
    Test-Case 'Keep the hotfix counter when normalizing release tags' {
        & $module {
            function script:Invoke-RestMethod {
                param($Uri, $Headers, $TimeoutSec)
                if ($Uri -cne 'https://api.github.com/repos/Larson-Logan/medal-sync/releases/tags/v0.2.0.03') { throw 'Unexpected release endpoint.' }
                return @{ draft=$false; prerelease=$false; tag_name='v0.2.0.03'; assets=@(@{
                    name='medal-sync-0.2.0.03-win-x64.zip'; digest=('sha256:' + ('a' * 64)); size=1024
                    browser_download_url='https://github.com/Larson-Logan/medal-sync/releases/download/v0.2.0.03/medal-sync-0.2.0.03-win-x64.zip'
                }) }
            }
        }
        try {
            foreach ($tag in @('0.2.0.03','v0.2.0.03')) { Assert-True ((Get-MedalRelease $tag).Version -ceq '0.2.0.03') 'Wrong release version.' }
        } finally { & $module { Remove-Item Function:script:Invoke-RestMethod } }
    }
    Test-Case 'Portable lifecycle refuses a native Windows layout before changing programs' {
        $root = New-Install 'native-layout'
        '{}' | Set-Content -LiteralPath (Join-Path $root 'bin/setup-layout.json')
        Refuses { Install-MedalRelease $root $package.path $package.manifest } '*native Windows installation*'
        Refuses { Install-MedalFresh $root $package.path $package.manifest } '*native Windows installation*'
        Refuses { Uninstall-MedalRelease $root } '*native Windows installation*'
        Assert-True ((Get-Content -LiteralPath (Join-Path $root 'bin/medal-sync.exe') -Raw) -eq '0.1.0') 'Changed a native program.'
    }
    Test-Case 'Accept verified package' {
        $read = Read-MedalReleasePackage $zip.path $zip.hash (Join-Path $scratch 'extracted')
        Assert-True ($read.version -eq '0.2.0') 'Wrong version.'
    }
    Test-Case 'Reject wrong archive digest before extraction' {
        Refuses { Read-MedalReleasePackage $zip.path ('0' * 64) (Join-Path $scratch 'bad-hash') } '*archive SHA-256 mismatch*'
        Assert-True (-not (Test-Path (Join-Path $scratch 'bad-hash'))) 'Created destination before verifying.'
    }
    Test-Case 'Reject changed payload with matching archive digest' {
        $bad = New-Package 'tampered'
        Set-Content -LiteralPath (Join-Path $bad.path 'medal-sync.exe') -Value 'tampered'
        $badZip = Zip-Package $bad 'tampered'
        Refuses { Read-MedalReleasePackage $badZip.path $badZip.hash (Join-Path $scratch 'tampered-out') } '*Payload SHA-256 mismatch*'
    }
    Test-Case 'Reject path traversal and duplicate entries' {
        foreach ($name in @('../escape', 'release.json')) {
            $path = Join-Path $scratch ([guid]::NewGuid().ToString('N') + '.zip')
            Copy-Item -LiteralPath $zip.path -Destination $path
            $archive = [IO.Compression.ZipFile]::Open($path, [IO.Compression.ZipArchiveMode]::Update)
            try { $null = $archive.CreateEntry($name) } finally { $archive.Dispose() }
            Refuses { Read-MedalReleasePackage $path (Get-FileHash -LiteralPath $path).Hash (Join-Path $scratch ([guid]::NewGuid().ToString('N'))) } '*archive entries*'
        }
    }
    Test-Case 'Reject prerelease versions, malformed versions and missing files' {
        foreach ($value in @('v1.0.0', '1.0.0-beta', '01.0.0', '../1.0.0', '1.0.0.1', '1.0.0.001', '1.0.0.00.1', 'v1.0.0.01')) { Refuses { Assert-MedalVersion $value } '*stable version*' }
        foreach ($value in @('1.0.0', '1.0.0.00', '1.0.0.01', '1.0.0.10', '1.0.0.100')) { $null = Assert-MedalVersion $value }
        Assert-True ((Assert-MedalVersion '1.0.0.10') -gt (Assert-MedalVersion '1.0.0.09')) 'Hotfix counter must compare numerically.'
        Assert-True ((Assert-MedalVersion '1.0.0.00') -gt (Assert-MedalVersion '1.0.0')) 'The first hotfix-counted release must be newer than its three-part version.'
        $bad = New-Package 'missing'
        Remove-Item -LiteralPath (Join-Path $bad.path 'medal-sync-launch.exe')
        $badZip = Zip-Package $bad 'missing'
        Refuses { Read-MedalReleasePackage $badZip.path $badZip.hash (Join-Path $scratch 'missing-out') } '*archive entries*'
    }
    Test-Case 'Install complete payload and retain original configuration and binaries' {
        $root = New-Install 'install'
        $null = Assert-MedalInstallPath $root
        $receiptPath = Install-MedalRelease $root $package.path $package.manifest
        $receipt = Get-Content -LiteralPath $receiptPath -Raw | ConvertFrom-Json
        Assert-True ($receipt.state -eq 'complete') 'Update incomplete.'
        Assert-True ((Get-Content -LiteralPath (Join-Path $root 'bin/medal-sync.exe') -Raw) -eq '0.2.0') 'No new CLI.'
        Assert-True ((Get-Content -LiteralPath (Join-Path (Split-Path $receiptPath) 'previous/medal-sync.exe') -Raw) -eq '0.1.0') 'No old CLI.'
        Assert-True ((Get-Content -LiteralPath (Join-Path $root 'config.json') -Raw) -eq '{"sentinel":"preserve"}') 'Changed config.'
        Assert-True ((Get-Content -LiteralPath (Join-Path $root 'device.json') -Raw) -eq '{"sentinel":"preserve"}') 'Changed identity.'
        Refuses { Install-MedalRelease $root $package.path $package.manifest } '*must be newer*'
    }
    Test-Case 'Reject all non-Ready and unknown ownership states' {
        $root = New-Install 'busy'
        foreach ($state in @('ACTIVE', 'DRAINING', 'PUBLISHING', 'RECOVERY_REQUIRED', 'STARTING', 'unknown')) {
            & $module { param($State) $script:TestJournal = "{`"state`":`"$State`",`"owner`":null,`"sessionId`":null}" } $state
            Refuses { Install-MedalRelease $root $package.path $package.manifest } '*not Ready*'
        }
        foreach ($journal in @('{"state":"CLEAN","owner":"PC-2","sessionId":null}', '{"state":"CLEAN","owner":null,"sessionId":"s-1"}')) {
            & $module { param($Journal) $script:TestJournal = $Journal } $journal
            Refuses { Install-MedalRelease $root $package.path $package.manifest } '*not Ready*'
        }
        & $module { $script:TestJournal = '{"state":"CLEAN","owner":null,"sessionId":null}' }
        $null = New-Item -ItemType Directory -Path (Join-Path $root 'sessions')
        '{}' | Set-Content -LiteralPath (Join-Path $root 'sessions/pending.json')
        Refuses { Install-MedalRelease $root $package.path $package.manifest } '*Unfinished local session*'
    }
    Test-Case 'Rollback both binaries after partial copy failure' {
        $root = New-Install 'copy-failure'
        $broken = New-Package 'broken'
        Remove-Item -LiteralPath (Join-Path $broken.path 'medal-sync-launch.exe')
        Refuses { Install-MedalRelease $root $broken.path $broken.manifest } '*does not exist*'
        foreach ($name in Get-MedalPayloadNames) { Assert-True ((Get-Content -LiteralPath (Join-Path $root "bin/$name") -Raw) -eq '0.1.0') 'Rollback missed a file.' }
    }
    Test-Case 'Rollback after failed smoke check' {
        $root = New-Install 'smoke-failure'
        & $module { $script:TestSmokeFailure = $true }
        Refuses { Install-MedalRelease $root $package.path $package.manifest } '*Synthetic smoke failure*'
        & $module { $script:TestSmokeFailure = $false }
        Assert-True ((Get-Content -LiteralPath (Join-Path $root 'bin/medal-sync.exe') -Raw) -eq '0.1.0') 'CLI not rolled back.'
        $receipt = Get-ChildItem -LiteralPath (Join-Path $root 'updates') -Recurse -Filter receipt.json
        Assert-True ((Get-Content -LiteralPath $receipt.FullName -Raw | ConvertFrom-Json).state -eq 'rolledBack') 'Rollback not recorded.'
    }
    Test-Case 'Refuse interrupted update evidence' {
        $root = New-Install 'interrupted'
        $null = New-Item -ItemType Directory -Path (Join-Path $root 'updates/prior')
        '{"state":"applying"}' | Set-Content -LiteralPath (Join-Path $root 'updates/prior/receipt.json')
        Refuses { Install-MedalRelease $root $package.path $package.manifest } '*Interrupted update requires recovery*'
    }
    Test-Case 'Reject unconfigured install and installation junction' {
        Refuses { Assert-MedalInstallPath (Join-Path $scratch 'absent') } '*existing configured installation*'
        Refuses { Assert-MedalInstallPath 'relative' } '*absolute local path*'
        if ($IsWindows) {
            $root = New-Install 'junction-target'
            $link = Join-Path $scratch 'junction'
            $null = New-Item -ItemType Junction -Path $link -Target $root
            Refuses { Assert-MedalInstallPath $link } '*junctions or symbolic links*'
            Remove-Item -LiteralPath $link -Force
        }
    }
    Test-Case 'Fresh install is usable without creating configuration or device identity' {
        $root = Join-Path $scratch 'fresh'
        $receiptPath = Install-MedalFresh $root $package.path $package.manifest
        Assert-True ((Get-Content -LiteralPath $receiptPath -Raw | ConvertFrom-Json).state -eq 'complete') 'Install incomplete.'
        Assert-True (Test-Path -LiteralPath (Join-Path $root 'bin/medal-sync-launch.exe')) 'No launcher.'
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $root 'config.json'))) 'Created configuration.'
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $root 'device.json'))) 'Created device identity.'
        Refuses { Install-MedalFresh $root $package.path $package.manifest } '*absent companion programs*'
        Refuses { Install-MedalFresh (New-Install 'configured-fresh') $package.path $package.manifest } '*absent companion programs*'
    }
    Test-Case 'Fresh install that fails before copying releases the session lock' {
        $root = Join-Path $scratch 'fresh-early-failure'
        $null = New-Item -ItemType Directory -Path $root
        # A file where the transaction folder belongs makes the receipt impossible to write.
        Set-Content -LiteralPath (Join-Path $root 'updates') -Value '{"state":"complete"}' -NoNewline
        $refused = $false
        try { $null = Install-MedalFresh $root $package.path $package.manifest } catch { $refused = $true }
        Assert-True $refused 'Install continued without its receipt.'
        Assert-True (-not [MedalTestMutex]::HeldElsewhere((& $module { $script:InstanceMutexName }))) 'Session lock left held after a failed fresh install.'
        foreach ($name in Get-MedalPayloadNames) { Assert-True (-not (Test-Path -LiteralPath (Join-Path $root "bin/$name"))) 'Copied programs after an early failure.' }
        Remove-Item -LiteralPath (Join-Path $root 'updates')
        $receiptPath = Install-MedalFresh $root $package.path $package.manifest
        Assert-True ((Get-Content -LiteralPath $receiptPath -Raw | ConvertFrom-Json).state -eq 'complete') 'Install after an early failure incomplete.'
    }
    Test-Case 'Fresh install rolls back failed smoke check' {
        $root = Join-Path $scratch 'fresh-failure'
        & $module { $script:TestSmokeFailure = $true }
        Refuses { Install-MedalFresh $root $package.path $package.manifest } '*Synthetic smoke failure*'
        & $module { $script:TestSmokeFailure = $false }
        foreach ($name in Get-MedalPayloadNames) { Assert-True (-not (Test-Path -LiteralPath (Join-Path $root "bin/$name"))) 'Partial installation retained.' }
    }
    Test-Case 'Uninstall restores startup and retains state, dependencies and original programs' {
        $root = New-Install 'uninstall'
        Set-Content -LiteralPath (Join-Path $root 'bin/rclone.exe') -Value 'dependency'
        $receiptPath = Uninstall-MedalRelease $root
        Assert-True (& $module { $script:StartupRestored }) 'Startup not restored.'
        Assert-True ((Get-Content -LiteralPath $receiptPath -Raw | ConvertFrom-Json).operation -eq 'uninstall') 'No uninstall receipt.'
        foreach ($name in Get-MedalPayloadNames) {
            Assert-True (-not (Test-Path -LiteralPath (Join-Path $root "bin/$name"))) 'Installed payload remains.'
            Assert-True (Test-Path -LiteralPath (Join-Path (Split-Path $receiptPath) "previous/$name")) 'Payload backup missing.'
        }
        Assert-True (Test-Path -LiteralPath (Join-Path $root 'bin/rclone.exe')) 'Deleted dependency.'
        Assert-True ((Get-Content -LiteralPath (Join-Path $root 'device.json') -Raw) -eq '{"sentinel":"preserve"}') 'Deleted identity.'
        $null = Uninstall-MedalRelease $root
        $null = Install-MedalFresh $root $package.path $package.manifest
        Assert-True ((Get-Content -LiteralPath (Join-Path $root 'bin/medal-sync.exe') -Raw) -eq '0.2.0') 'Reinstall failed.'
        Assert-True ((Get-Content -LiteralPath (Join-Path $root 'device.json') -Raw) -eq '{"sentinel":"preserve"}') 'Reinstall changed identity.'
    }
    Test-Case 'Uninstall refuses pending sessions and remaining startup references' {
        $root = New-Install 'uninstall-busy'
        & $module { $script:TestJournal = '{"state":"ACTIVE","owner":null,"sessionId":null}' }
        Refuses { Uninstall-MedalRelease $root } '*not Ready*'
        & $module {
            $script:TestJournal = '{"state":"CLEAN","owner":null,"sessionId":null}'
            function script:Restore-MedalStartup { throw 'Synthetic remaining startup reference.' }
        }
        Refuses { Uninstall-MedalRelease $root } '*remaining startup reference*'
        Assert-True (Test-Path -LiteralPath (Join-Path $root 'bin/medal-sync.exe')) 'Removed binary with startup reference.'
        & $module { function script:Restore-MedalStartup { $script:StartupRestored = $true } }
    }
    Test-Case 'Installer and uninstaller refuse active processes' {
        & $module { function script:Get-Process { return 'synthetic active process' } }
        Refuses { Install-MedalFresh (Join-Path $scratch 'active-fresh') $package.path $package.manifest } '*Quit Medal*'
        Refuses { Uninstall-MedalRelease (New-Install 'active-uninstall') } '*Quit Medal*'
        & $module { function script:Get-Process { return $null } }
    }
    Test-Case 'Updates check readiness with setup check before taking the session lock, then release it' {
        $root = New-Install 'lock-order'
        & $module { $script:TestCommands.Clear() }
        $null = Install-MedalRelease $root $package.path $package.manifest
        $commands = & $module { @($script:TestCommands) }
        Assert-True ($commands -ccontains 'setup check') 'Readiness was not checked with setup check.'
        Assert-True ($commands -cnotcontains 'status') 'status refuses while setup is open; it must not be used.'
        Assert-True (-not [MedalTestMutex]::HeldElsewhere((& $module { $script:InstanceMutexName }))) 'Session lock left held after update.'
        $uninstall = New-Install 'lock-order-uninstall'
        $null = Uninstall-MedalRelease $uninstall
        $null = Install-MedalFresh $uninstall $package.path $package.manifest
        Assert-True (-not [MedalTestMutex]::HeldElsewhere((& $module { $script:InstanceMutexName }))) 'Session lock left held after reinstall.'
    }
    Test-Case 'A running supervisor refuses update, uninstall and reinstall' {
        $root = New-Install 'supervised'
        $release = [MedalTestMutex]::HoldElsewhere((& $module { $script:InstanceMutexName }))
        try {
            Refuses { Install-MedalRelease $root $package.path $package.manifest } '*Quit Medal normally*'
            Refuses { Uninstall-MedalRelease $root } '*Quit Medal normally*'
            Assert-True ((Get-Content -LiteralPath (Join-Path $root 'bin/medal-sync.exe') -Raw) -eq '0.1.0') 'Changed programs while supervised.'
        } finally { $null = $release.Set() }
        $fresh = Join-Path $scratch 'supervised-fresh'
        $release = [MedalTestMutex]::HoldElsewhere((& $module { $script:InstanceMutexName }))
        try { Refuses { Install-MedalFresh $fresh $package.path $package.manifest } '*session or another installer*' }
        finally { $null = $release.Set() }
    }
    Test-Case 'Operations refuse without the setup lock' {
        Exit-MedalMaintenance
        try {
            Refuses { Install-MedalRelease (New-Install 'unlocked') $package.path $package.manifest } '*setup lock*'
            Refuses { Uninstall-MedalRelease (New-Install 'unlocked-uninstall') } '*setup lock*'
            Refuses { Install-MedalFresh (Join-Path $scratch 'unlocked-fresh') $package.path $package.manifest } '*setup lock*'
        } finally { Enter-MedalMaintenance }
        Refuses { Enter-MedalMaintenance } '*already holds the setup lock*'
    }
    Test-Case 'Only the status view open asks to exit it' {
        $view = [Threading.Mutex]::new($false, (& $module { $script:StatusViewMutexName }))
        try {
            & $module { function script:Get-Process([string[]]$Name) { if ($Name -contains 'medal-sync-launch') { return 'synthetic launcher' } } }
            Refuses { Install-MedalRelease (New-Install 'view-update') $package.path $package.manifest } '*status view is still open*'
            Refuses { Uninstall-MedalRelease (New-Install 'view-uninstall') } '*status view is still open*'
            Refuses { Install-MedalFresh (Join-Path $scratch 'view-fresh') $package.path $package.manifest } '*status view is still open*'
            # A second launcher is a supervisor or a starting launch, and Medal may still be open.
            & $module { function script:Get-Process([string[]]$Name) { if ($Name -contains 'medal-sync-launch') { return @('view', 'supervisor') } } }
            Refuses { Install-MedalRelease (New-Install 'view-supervised') $package.path $package.manifest } '*Quit Medal*'
            & $module { function script:Get-Process([string[]]$Name) { if ($Name -contains 'Medal') { return 'synthetic Medal' } elseif ($Name -contains 'medal-sync-launch') { return 'view' } } }
            Refuses { Install-MedalRelease (New-Install 'view-medal') $package.path $package.manifest } '*Quit Medal*'
        } finally {
            $view.Dispose()
            & $module { function script:Get-Process { return $null } }
        }
        # The same lone launcher without the view's mutex is not the view.
        & $module { function script:Get-Process([string[]]$Name) { if ($Name -contains 'medal-sync-launch') { return 'synthetic launcher' } } }
        try { Refuses { Install-MedalRelease (New-Install 'launcher-only') $package.path $package.manifest } '*Quit Medal*' }
        finally { & $module { function script:Get-Process { return $null } } }
    }
    Write-Output "PASS: $script:passed release/updater tests"
} finally {
    Exit-MedalMaintenance
    if ([IO.Path]::GetDirectoryName($scratch) -ne [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())) { throw 'Unexpected test scratch path.' }
    Remove-Item -LiteralPath $scratch -Recurse -Force
}
