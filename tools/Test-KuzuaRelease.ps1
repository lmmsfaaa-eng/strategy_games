param(
    [Parameter(Mandatory)][string]$Archive,
    [Parameter(Mandatory)][string]$WorkDirectory,
    [switch]$CaptureFrames
)

$ErrorActionPreference = 'Stop'
$zip = (Resolve-Path -LiteralPath $Archive).Path
$work = [IO.Path]::GetFullPath($WorkDirectory)
if (Test-Path -LiteralPath $work) { throw 'Choose a fresh verification directory.' }
New-Item -ItemType Directory -Path $work | Out-Null
$game = Join-Path $work 'extracted'
Expand-Archive -LiteralPath $zip -DestinationPath $game
$exe = Join-Path $game 'Kuzua.exe'
$version = (Get-Content -LiteralPath (Join-Path $game 'version.txt') -Raw).Trim()
$logs = (New-Item -ItemType Directory -Path (Join-Path $work 'logs')).FullName
$profiles = (New-Item -ItemType Directory -Path (Join-Path $work 'profiles')).FullName
$oldAppData = $env:APPDATA

function Start-Game([string]$SeatProfile, [string]$Log, [string[]]$Flags, [switch]$Visible) {
    $env:APPDATA = (New-Item -ItemType Directory -Path (Join-Path $profiles $SeatProfile) -Force).FullName
    [string[]]$arguments = if ($Visible) { '--windowed','--resolution','1440x810' } else { '--headless' }
    $arguments += @('--log-file',('"' + $Log + '"'),'--') + $Flags
    if ($Visible) { Start-Process -FilePath $exe -ArgumentList $arguments -WorkingDirectory $game -PassThru }
    else { Start-Process -FilePath $exe -ArgumentList $arguments -WorkingDirectory $game -WindowStyle Hidden -PassThru }
}

function Read-GameResult([string]$Name, [Diagnostics.Process]$Process, [string]$Log, [datetime]$Deadline) {
    $remaining = [int][Math]::Max(0, ($Deadline - [datetime]::UtcNow).TotalMilliseconds)
    if (!$Process.WaitForExit($remaining)) { throw "Timed out: $Name" }
    $data = Get-Content -LiteralPath $Log -Raw
    if ($Process.ExitCode -ne 0 -or $data -match '(?m)^(SCRIPT )?ERROR:') {
        throw "Failed: $Name. See $Log"
    }
    return $data
}

function Test-SingleGame([string]$Name, [string[]]$Flags, [string]$Expected, [switch]$Visible) {
    $log = Join-Path $logs "$Name.log"
    $process = Start-Game -SeatProfile 'offline' -Log $log -Flags $Flags -Visible:$Visible
    try {
        $data = Read-GameResult $Name $process $log ([datetime]::UtcNow.AddSeconds(35))
        if ($Expected -and $data -notmatch $Expected) { throw "Missing check result: $Name" }
        Write-Output "PASS $Name"
    } finally {
        if (!$process.HasExited) { Stop-Process -Id $process.Id }
    }
}

function Test-FivePlayers([string]$Name, [string]$HostFlag, [string]$GuestFlag, [string]$Expected, [switch]$Chat) {
    $runs = @()
    try {
        for ($i = 0; $i -lt 5; $i++) {
            $log = Join-Path $logs "$Name-$i.log"
            $flag = if ($i -eq 0) { $HostFlag } else { $GuestFlag }
            $flags = @($flag)
            if ($Name -in @('save-five','resume-five','council-five')) { $flags += '--race-check' }
            if ($Name -eq 'council-five') { $flags += '--council-check' }
            if ($Name -eq 'market-five') { $flags += '--basket-check' }
            if ($Name -eq 'naval-five') { $flags += '--naval-check' }
            if ($Name -like 'campaign-*') { $flags += '--campaign-check' }
            $process = Start-Game -SeatProfile "seat-$i" -Log $log -Flags $flags
            $runs += @{ Process = $process; Log = $log }
            if ($i -eq 0) { Start-Sleep -Milliseconds 1000 }
        }
        $deadline = [datetime]::UtcNow.AddSeconds(35)
        $results = foreach ($run in $runs) {
            Read-GameResult $Name $run.Process $run.Log $deadline
        }
        if ($results[0] -notmatch $Expected -or @($results | Where-Object { $_ -match 'guestStarted=True.*filteredWorld=True' }).Count -ne 4) {
            throw "Expected five participating players and the state transition for $Name."
        }
        if ($Name -in @('save-five','resume-five','council-five') -and
            @($results | Where-Object { $_ -match 'Lobby races: .*=Pigfolk,Elves,Orcs,Pigfolk,Elves' }).Count -ne 5) {
            throw "Race mismatch in $Name"
        }
        if ($Name -eq 'council-five' -and
            (@($results | Where-Object { $_ -match 'private=True opened=True' }).Count -ne 5 -or
             @($results | Where-Object { $_ -match 'opened=True paid=True' }).Count -ne 3)) {
            throw 'Council did not confirm all private views and exactly three payments.'
        }
        if ($Name -eq 'naval-five' -and (($results -join ' ') -notmatch 'Naval seat=2, landed=True.*success=True' -or ($results -join ' ') -notmatch 'Naval seat=3, landed=False, cargo=True, success=True')) { throw 'Guest transport failed' }
        if ($Chat -and (@($results | Where-Object { $_ -match 'public=True.*correctAudience=True' }).Count -ne 5 -or
                        @($results | Where-Object { $_ -match 'privateReceived=True' }).Count -ne 2)) {
            throw 'Chat was not delivered exclusively to the expected players.'
        }
        if ($Name -like 'campaign-*') {
            $seats = foreach ($guest in $results[1..4]) {
                if ($guest -notmatch 'guestStarted=True, seat=([2-5]),') { throw 'Missing guest seat' }
                $Matches[1]
            }
            if (($seats | Sort-Object -Unique) -join '' -ne '2345') { throw 'Duplicate seat' }
            if ($Name -eq 'campaign-save') { $script:originalSeats = $seats -join ',' }
            elseif (($seats -join ',') -ne $script:originalSeats) { throw 'Guest profiles swapped seats' }
            if ($results[[array]::IndexOf($seats,'2')+1] -notmatch 'seat=2, cargoCue=Delivery') { throw 'Missing remote delivery' }
        }
        Write-Output "PASS $Name"
    } finally {
        foreach ($run in $runs) {
            if (!$run.Process.HasExited) { Stop-Process -Id $run.Process.Id }
        }
    }
}

try {
    Test-SingleGame 'release' @('--verify-release') "version=$([regex]::Escape($version)), menu=True"
    foreach ($check in @('camera','mines','recruits','peoples','frames','defence','fog-memory','council','relations','neighbors','coal','skirmish')) {
        Test-SingleGame $check @("--verify-$check") ("${check}: completed")
    }
    Test-SingleGame 'fleet' @('--verify-fleet') 'neutral=True, reply=True, mutual=True, lost=True'
    Test-SingleGame 'landing' @('--verify-landing') 'aboard=True, landed=True, returned=True'
    Test-SingleGame 'port' @('--verify-port') 'moving=True, partial=True, returned=True'
    Test-SingleGame 'siege' @('--verify-siege') 'repair=True, ruins=True, rebuilt=True, neutral=True, defended=True'
    Test-SingleGame 'development' @('--verify-development') 'gated=True, cap=True, saved=True, refund=True, trained=True, farm=True'
    Test-SingleGame 'tutorial' @('--verify-tutorial') 'previous local game restored'
    Test-SingleGame 'terrain' @('--verify-terrain') 'ground picking max error'
    Test-SingleGame 'frontiers' @('--verify-frontiers') 'Frontier OK restored yard and gate'
    Test-SingleGame 'parallel-supply' @('--verify-parallel-suppliers') 'assembled=True'
    Test-SingleGame 'market' @('--verify-market') 'Market OK empty return and overflow'
    Test-SingleGame 'economy' @('--verify-economy') 'mined=True, dispatched=True, received=True, refined=True, allGoods=True'
    foreach ($map in @('Atlas','World','Valley','Tundra','Basin')) {
        Test-SingleGame "production-$map" @('--verify-industrial-start',"--industrial-map=$map") 'direct=True, factories=11, products=11, vehicle=True'
    }
    Test-SingleGame 'tactics' @('--verify-tactics') 'patrol=True, save=True, neutral=True, hold=True, sweep=True, rally=True, stop=True'
    Test-SingleGame 'commands' @('--verify-commands') 'walking=True, workAnimation=True, visibleCargo=True'
    Test-SingleGame 'convoy' @('--verify-convoys') 'capturedOnlyTarget=True, armedRaid=True'
    Test-SingleGame 'fog' @('--verify-vision') 'hidden=True, scout=True, memory=True, saved=True'
    Test-SingleGame 'audio' @('--verify-audio') 'score=True, slider=True, notice=True, mute=True, resumes=True, expires=True'
    Test-SingleGame 'labor-save' @('--verify-save') 'loaded=True, workerCargo=True, continued=True'
    Test-FivePlayers 'council-five' '--verify-lobby-host' '--verify-lobby-guest' 'Council online seat=1 private=True opened=True paid=True'
    Test-FivePlayers 'market-five' '--verify-lobby-host' '--verify-lobby-guest' 'Exchange five: basket=True'
    Test-FivePlayers 'trade-and-battle' '--verify-lobby-host' '--verify-lobby-guest' 'delivery=True, robbery=True, escortCombat=True'
    Test-FivePlayers 'save-five' '--verify-lobby-save' '--verify-lobby-guest' 'saved four guest seats and cargo'
    Test-FivePlayers 'resume-five' '--verify-lobby-resume' '--verify-lobby-guest' 'returningSeats=True, delivered=True'
    Test-FivePlayers 'campaign-save' '--verify-lobby-host' '--verify-lobby-guest' '(?s)delivery=True, robbery=True, escortCombat=True.*Campaign checkpoint: receiver=15, cargo=1, Партия сохранена'
    Test-FivePlayers 'campaign-resume' '--verify-lobby-resume' '--verify-lobby-guest' '(?s)combat=True, finalStock=16.*returningSeats=True, delivered=True'
    Test-FivePlayers 'naval-five' '--verify-lobby-host' '--verify-lobby-guest' 'Naval seat=1, landed=True, cargo=True, success=True'
    Test-FivePlayers 'chat-five' '--verify-chat-host' '--verify-chat-guest' 'correctAudience=True' -Chat
    if ($CaptureFrames) {
        foreach ($scene in @('races','council','result','builder')) {
            Test-SingleGame "frame-$scene" @("--capture-$scene") '' -Visible
        }
        Test-SingleGame 'frame-map' @('--capture-map') '' -Visible
        Test-SingleGame 'frame-range' @('--capture-range') '' -Visible
        Test-SingleGame 'frame-trade' @('--capture-trade') '' -Visible
        Test-SingleGame 'frame-fleet' @('--capture-fleet') '' -Visible
        Test-SingleGame 'frame-landing' @('--capture-landing') '' -Visible
        Test-SingleGame 'frame-port' @('--capture-port') '' -Visible
        Test-SingleGame 'frame-siege' @('--capture-siege') '' -Visible
        Test-SingleGame 'frame-barracks' @('--capture-barracks') '' -Visible
        Test-SingleGame 'frame-buildings' @('--capture-buildings') '' -Visible
        Test-SingleGame 'frame-troops' @('--capture-troops') '' -Visible
        Test-SingleGame 'frame-menu' @('--capture-menu') '' -Visible
        Test-SingleGame 'frame-tutorial' @('--verify-tutorial','--capture-tutorial') 'all ten lessons passed' -Visible
        Test-SingleGame 'frame-production' @('--verify-industrial-start','--capture-industrial-start') 'vehicle=True' -Visible
        Test-SingleGame 'frame-fog' @('--capture-vision') '' -Visible
        $frames = (New-Item -ItemType Directory -Path (Join-Path $work 'screenshots')).FullName
        foreach ($frame in @('map','range','trade','fleet','landing','port','siege','barracks','buildings','troops','menu','tutorial','first-armor','fog')) {
            Copy-Item -LiteralPath (Join-Path $game "Kuzua-$frame.png") -Destination $frames
        }
    }
    Set-Content -LiteralPath (Join-Path $work 'verification.txt') -Encoding utf8 -Value "Kuzua $version - automated tests passed."
} finally {
    $env:APPDATA = $oldAppData
}
