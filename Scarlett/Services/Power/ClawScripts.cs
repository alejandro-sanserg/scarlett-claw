using Scarlett.Services.Devices;
using System;
using System.Linq;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// The scripts Scarlett runs as administrator on an MSI Claw: the handoff between MSI Center M and Scarlett, and the helper
    /// that writes power limits, fans and the charge limit. The firmware takes those only from an administrator, through the same
    /// interface MSI Center M uses (the WMI class MSI_ACPI). The helper knows a fixed list of requests and checks each value itself.
    /// <para>The interface's block numbers are facts found in the open: Handheld Companion's ClawA1M.cs, the Linux driver msi-wmi-platform
    /// (kernel.org), and read back on a Claw 8 EX AI+.</para>
    /// </summary>
    internal static class ClawScripts
    {
        internal static readonly string[] Services = { "MSI Foundation Service" };
        /// <summary>MSI Center M's programs, as they run on the Claw: its window, what starts it, its server with a part for each job.</summary>
        internal static readonly string[] Processes =
        {
            "MSI Center M", "MSI_Center_M_Launcher", "MSI_Center_M_Server", "MSI_Center_M_Updater", "MSIAPService", "MSIQuickSettings",
            "MSI_Center_M_Server_Battery", "MSI_Center_M_Server_ControlMode", "MSI_Center_M_Server_GameLibrary", "MSI_Center_M_Server_LiveUpdate",
            "MSI_Center_M_Server_MediaGallery", "MSI_Center_M_Server_MysticLight", "MSI_Center_M_Server_Nahimic",
            "MSI_Center_M_Server_NoiseCancellation", "MSI_Center_M_Server_Service", "MSI_Center_M_Server_Storage", "MSI_Center_M_Server_UserScenario"
        };
        /// <summary>The tasks that start MSI Center M with Windows.</summary>
        internal static readonly string[] Tasks = { "MSI_Center_M_Server", "MSI_Center_M_Updater" };
        internal const string HelperTask = "ScarlettClawPower";

        internal sealed record HelperSettings(string PipeName, string UserSid, int MinWatts, int MaxWatts, int MaxBoost,
            int IdleSeconds = LegionHelperProtocol.IdleSeconds);

        private const string FansTurn = "Step-Fans ([DateTime]::UtcNow)";

        internal static string HelperScript(HelperSettings s)
        {
            if (!HelperScripts.ValidSid(s.UserSid)) throw new ArgumentException("Not a user SID: " + s.UserSid, nameof(s));
            if (!HelperScripts.ValidPipeName(s.PipeName)) throw new ArgumentException("Not a pipe name: " + s.PipeName, nameof(s));
            if (s.MinWatts < 1 || s.MaxWatts < s.MinWatts || s.MaxBoost < s.MaxWatts + ClawModel.BoostAbove || s.MaxBoost > 99) throw new ArgumentException("Not a power range", nameof(s));
            string temps = string.Join(",", ClawFans.Temperatures);
            string gone = $$"""
                # Scarlett is gone (closed, crashed or ended): neither a boost nor its fans outlive it.
                if (([DateTime]::UtcNow - $idleSince).TotalSeconds -ge {{LegionHelperProtocol.LevelAfterSeconds}}) {
                    if ($levelLater -gt 0) { Take-BoostOff }
                    if ($curve) { $curve = $null; try { Restore-Fans } catch { } }
                }
                {{FansTurn}}
                """;
            return $$"""
                {{LegionHelperProtocol.Marker}}{{ClawHelperProtocol.Version}}
                # Written by Scarlett's device-control handoff, started elevated by the {{HelperTask}} task on an MSI Claw. Serves
                # \\.\pipe\{{s.PipeName}} to the signed-in user, takes only the requests below, checks every value itself.
                $ErrorActionPreference = 'Stop'
                try { [System.Diagnostics.Process]::GetCurrentProcess().PriorityClass = [System.Diagnostics.ProcessPriorityClass]::AboveNormal } catch { }
                $pipeName = '{{s.PipeName}}'
                $userSid = '{{s.UserSid}}'
                $minWatts = {{s.MinWatts}}
                $maxWatts = {{s.MaxWatts}}
                $maxBoost = {{s.MaxBoost}}
                $boostAbove = {{ClawModel.BoostAbove}}
                $idleSeconds = {{s.IdleSeconds}}
                $self = $PSCommandPath
                $stamp = $null
                $home1 = $null
                if ($self) { $stamp = (Get-Item -LiteralPath $self).LastWriteTimeUtc; $home1 = Split-Path $self }
                # ── The firmware ──
                $firmware = $null
                function Get-Claw {
                    if (-not $script:firmware) {
                        $script:firmware = Get-WmiObject -Namespace root\WMI -Class MSI_ACPI | Where-Object { $_.InstanceName -eq 'ACPI\PNP0C14\0_0' } | Select-Object -First 1
                    }
                    $script:firmware
                }
                # A 32 byte package: the block, then its values. The answer begins with 1 when the firmware knows the block.
                function Send-Claw([string]$method, [byte[]]$values) {
                    $f = Get-Claw
                    $in = $f.PSBase.InvokeMethod('Get_WMI', $null, $null)   # the same form, filled in by the firmware itself
                    $data = [System.Management.ManagementBaseObject]$in.PSBase.Properties['Data'].Value
                    $package = New-Object byte[] 32
                    [Array]::Copy($values, $package, $values.Length)
                    $data.PSBase.Properties['Bytes'].Value = $package
                    $in.PSBase.Properties['Data'].Value = $data
                    $f.PSBase.InvokeMethod($method, $in, $null)
                }
                function Read-Claw([string]$method, [int]$block) {
                    # Only blocks whose meaning is known are ever read, and fewer are written.
                    if (@('Get_AP 0', 'Get_AP 1', 'Get_Data 215', 'Get_Fan 0', 'Get_Fan 1', 'Get_Fan 2', 'Get_Temperature 1', 'Get_Temperature 2') -notcontains "$method $block") { throw 'not a known block' }
                    try { $out = Send-Claw $method ([byte[]]@($block)) } catch { $script:firmware = $null; $out = Send-Claw $method ([byte[]]@($block)) }
                    $bytes = [byte[]]([System.Management.ManagementBaseObject]$out.PSBase.Properties['Data'].Value).PSBase.Properties['Bytes'].Value
                    if (-not $bytes -or $bytes.Length -lt 9 -or $bytes[0] -ne 1) { throw "no answer to $method $block" }
                    , [byte[]]$bytes[1..($bytes.Length - 1)]
                }
                # A write is answered like a reading: 0 in front is a no. An answer without bytes says nothing either way.
                function Test-Refused($out) {
                    try { $bytes = [byte[]]([System.Management.ManagementBaseObject]$out.PSBase.Properties['Data'].Value).PSBase.Properties['Bytes'].Value } catch { return $false }
                    $bytes -and $bytes[0] -eq 0
                }
                function Write-Claw([string]$method, [int]$block, [byte[]]$values) {
                    $data = $method -eq 'Set_Data' -and @(80, 81, 210, 212, 215) -contains $block -and $values.Length -eq 1
                    $fan = $method -eq 'Set_Fan' -and @(1, 2) -contains $block -and $values.Length -eq 8
                    if (-not ($data -or $fan)) { throw 'not a known block' }
                    $all = [byte[]](@([byte]$block) + $values)
                    try { $out = Send-Claw $method $all } catch { $script:firmware = $null; $out = Send-Claw $method $all }
                    if (Test-Refused $out) { throw "the firmware refused $method $block" }
                }
                # What was written shows a moment later. Whether $done says so by then.
                function Test-Taken([scriptblock]$done) {
                    foreach ($wait in 0, 50, 200) {
                        if ($wait) { Start-Sleep -Milliseconds $wait }
                        if (& $done) { return $true }
                    }
                    $false
                }
                function State-File([string]$name) { if ($home1) { Join-Path $home1 $name } }
                # ── Power limits ──
                # Who decides about the watts: 0x40 is the program, the lowest bits a mode (6 is MSI's own manual one), the two
                # highest stay as the firmware has them. The first limits go in from below, later ones so that they never cross.
                $has = $null
                $ownerBefore = $null
                $levelLater = 0
                function Get-Owner { [int](Read-Claw 'Get_AP' 0)[2] }
                # Who decided before Scarlett, kept in a file for a helper that starts after this one.
                function Keep-Owner($owner) {
                    $script:ownerBefore = $owner
                    $file = State-File 'claw-limits-owner.txt'
                    if (-not $file) { return }
                    if ($null -eq $owner) { Remove-Item -LiteralPath $file -Force -ErrorAction SilentlyContinue }
                    else { Set-Content -LiteralPath $file -Value $owner -Encoding ASCII }
                }
                if (($home1) -and (Test-Path -LiteralPath (State-File 'claw-limits-owner.txt'))) {
                    $kept = (Get-Content -LiteralPath (State-File 'claw-limits-owner.txt') -Raw).Trim()
                    if ($kept -match '^\d{1,3}$' -and [int]$kept -ge 0x80 -and [int]$kept -le 0xFF) { $ownerBefore = [int]$kept }
                }
                function Set-Limits([int]$steady, [int]$boost) {
                    $owner = Get-Owner
                    if (($owner -band 0x80) -eq 0) { throw 'the firmware does not say who sets the limits' }
                    $ours = ($owner -band 0xC0) -bor 0x46
                    if ($owner -ne $ours) {
                        $script:has = $null
                        Keep-Owner $owner
                        Write-Claw 'Set_Data' 210 ([byte[]]@($ours))
                        if (-not (Test-Taken { (Get-Owner) -eq $ours })) { throw 'the firmware did not take who sets the limits' }
                    }
                    $want = "$steady/$boost"
                    if ($script:has -ne $want) {
                        $old = $script:has
                        $script:has = $null
                        if (-not $old) { Write-Claw 'Set_Data' 80 ([byte[]]@($minWatts)) }
                        if (-not $old -or $boost -ge [int]($old -split '/')[1]) {
                            # Also when the boost is refused: the chip must not be left at the lowest limit.
                            try { Write-Claw 'Set_Data' 81 ([byte[]]@($boost)) } finally { Write-Claw 'Set_Data' 80 ([byte[]]@($steady)) }
                        } else {
                            Write-Claw 'Set_Data' 80 ([byte[]]@($steady))
                            Write-Claw 'Set_Data' 81 ([byte[]]@($boost))
                        }
                        $script:has = $want
                    }
                    $script:levelLater = $(if ($boost -gt $steady + $boostAbove) { $steady } else { 0 })
                    "ok limits steady $steady boost $boost owner $owner"
                }
                # The same watts without the boost, once Scarlett is gone.
                function Take-BoostOff {
                    $level = $levelLater
                    $script:levelLater = 0
                    try { $null = Set-Limits $level ($level + $boostAbove) } catch { }
                }
                # A middle limit stays behind, and whoever decided before decides again.
                function Clear-Limits {
                    if (-not $script:has -and $null -eq $script:ownerBefore) { return }
                    try { $null = Set-Limits 17 19 }
                    finally {
                        if ($null -ne $script:ownerBefore) { Write-Claw 'Set_Data' 210 ([byte[]]@($script:ownerBefore)) }
                        Keep-Owner $null
                        $script:has = $null
                        $script:levelLater = 0
                    }
                }
                # ── Charge limit ── the highest bit says whether it holds, the rest is the percentage
                function Get-Charge {
                    $said = [int](Read-Claw 'Get_Data' 215)[0]
                    $percent = $said -band 0x7F
                    if ($percent -lt 20 -or $percent -gt 100) { throw 'the firmware gives no charge limit' }
                    , @([int](($said -band 0x80) -ne 0), $percent)
                }
                function Set-Charge([int]$percent) {
                    $was = Get-Charge
                    $value = $(if ($percent -ge 100) { $was[1] } else { 0x80 -bor $percent })
                    Write-Claw 'Set_Data' 215 ([byte[]]@($value))
                    $now = Get-Charge
                    if ($percent -ge 100 -and $now[0] -ne 0) { throw 'the firmware kept the charge limit' }
                    if ($percent -lt 100 -and ($now[0] -ne 1 -or $now[1] -ne $percent)) { throw 'the firmware did not take the charge limit' }
                    "ok charge on $($now[0]) percent $($now[1]) was $($was[1])"
                }
                # ── Fans ──
                # Six speeds at six temperatures of the chip. The firmware's own curve goes by a sensor far behind the chip, so it
                # is given one speed for all of its zones, with a safety net in the hot ones, and that speed follows the chip.
                $degrees = @({{temps}})
                $curve = $null        # what Scarlett asked for; none: the firmware decides
                $factory = $null      # the firmware's own block of each fan, as read before the first write
                $taken = $false       # the fans follow the block written here
                $paused = $false      # asleep
                $smooth = $null
                $asked = $null
                $coolSince = $null
                $tickAt = [DateTime]::MinValue
                $heatAt = [DateTime]::MinValue
                $lookAt = [DateTime]::MinValue
                $retryAt = [DateTime]::MinValue
                $trouble = ''
                $heat = $null
                # The zone named THRM follows the chip within a second; the other one never moves.
                function Get-Heat {
                    try {
                        if (-not $script:heat) {
                            $zone = (New-Object System.Diagnostics.PerformanceCounterCategory('Thermal Zone Information')).GetInstanceNames() | Where-Object { $_ -match 'THRM$' } | Select-Object -First 1
                            if (-not $zone) { return $null }
                            $script:heat = New-Object System.Diagnostics.PerformanceCounter('Thermal Zone Information', 'High Precision Temperature', $zone, $true)
                        }
                        $t = $script:heat.NextValue() / 10 - 273.15
                        if ($t -gt 0 -and $t -lt 125) { $t }
                    } catch { $script:heat = $null }
                }
                function Get-FanControl { [int](Read-Claw 'Get_AP' 1)[0] }
                function Set-FanControl([bool]$ours) {
                    $now = Get-FanControl
                    $want = $(if ($ours) { $now -bor 0x80 } else { $now -band 0x7F })
                    if ($now -eq $want) { return }
                    Write-Claw 'Set_Data' 212 ([byte[]]@($want))
                    if (-not (Test-Taken { ((Get-FanControl) -band 0x80) -eq ($want -band 0x80) })) { throw 'the firmware did not take who sets the fans' }
                }
                # Six speeds for one fan; the first and the last byte are the firmware's and go back as they came.
                function Set-FanBlock([int]$fan, [int[]]$speeds) {
                    $block = [byte[]](Read-Claw 'Get_Fan' $fan)[0..7]
                    $text = $speeds -join ','
                    if (($block[1..6] -join ',') -eq $text) { return }
                    for ($i = 0; $i -lt 6; $i++) { $block[$i + 1] = [byte]$speeds[$i] }
                    Write-Claw 'Set_Fan' $fan $block
                    if (-not (Test-Taken { ([byte[]](Read-Claw 'Get_Fan' $fan)[1..6] -join ',') -eq $text })) { throw "fan $fan did not take its speeds" }
                }
                function Test-Factory($f) {
                    if ($f.Count -ne 14) { return $false }
                    foreach ($at in 0, 7) {
                        for ($i = 0; $i -lt 7; $i++) {
                            if ($f[$at + $i] -lt 20 -or $f[$at + $i] -gt {{ClawFans.Fastest}}) { return $false }
                            if ($i -gt 0 -and $f[$at + $i] -lt $f[$at + $i - 1]) { return $false }
                        }
                    }
                    $true
                }
                # What the firmware does by itself. Kept in a file before anything is written, for a helper that starts after a crash.
                function Read-Factory {
                    $file = State-File 'claw-fans-factory.txt'
                    if ($file -and (Test-Path -LiteralPath (State-File 'claw-fans-taken.txt')) -and (Test-Path -LiteralPath $file)) {
                        $kept = @(((Get-Content -LiteralPath $file -Raw).Trim() -split ',') | ForEach-Object { [int]$_ })
                        if (Test-Factory $kept) { $script:factory = $kept; return }
                    }
                    # Left on by the maker's software when it was ended; its speeds are then what stood here before Scarlett.
                    Set-FanControl $false
                    $now = @(@([byte[]](Read-Claw 'Get_Fan' 1)[1..7]) + @([byte[]](Read-Claw 'Get_Fan' 2)[1..7]) | ForEach-Object { [int]$_ })
                    if (-not (Test-Factory $now)) { throw "the firmware's own fan speeds look wrong: $($now -join ',')" }
                    if ($file) { Set-Content -LiteralPath $file -Value ($now -join ',') -Encoding ASCII }
                    $script:factory = $now
                }
                function Restore-Fans {
                    $script:smooth = $script:asked = $script:coolSince = $null
                    $mark = State-File 'claw-fans-taken.txt'
                    if (-not $script:taken) { return }
                    $bad = $null
                    try { Set-FanBlock 1 $factory[0..5] } catch { $bad = $_.Exception.Message }
                    try { Set-FanBlock 2 $factory[7..12] } catch { $bad = $_.Exception.Message }
                    try { Set-FanControl $false } catch { $bad = $_.Exception.Message }
                    if ($bad) { throw $bad }
                    $script:taken = $false
                    if ($mark) { Remove-Item -LiteralPath $mark -Force -ErrorAction SilentlyContinue }
                }
                function Get-CurveSpeed([int[]]$points, [double]$t) {
                    $slow = {{ClawFans.Slowest}}
                    if ($t -le $degrees[0]) { return [Math]::Max($points[0], $slow) }
                    for ($i = 1; $i -lt 6; $i++) {
                        if ($t -gt $degrees[$i]) { continue }
                        $from = [Math]::Max($points[$i - 1], $slow); $to = [Math]::Max($points[$i], $slow)
                        return [int][Math]::Round($from + ($to - $from) * ($t - $degrees[$i - 1]) / ($degrees[$i] - $degrees[$i - 1]))
                    }
                    [Math]::Max($points[5], $slow)
                }
                # The slowest this firmware's own numbers allow: when it is hot, a curve cools about as well as the factory's.
                function Get-SafeCurve([int[]]$points) {
                    $least = @(0, 0, {{ClawFans.Slowest}}, {{ClawFans.Slowest}}, ([Math]::Max($factory[4], $factory[11]) - 10), ([Math]::Max($factory[6], $factory[13])))
                    $last = 0
                    foreach ($i in 0..5) { $last = [Math]::Max($last, [Math]::Max($points[$i], $least[$i])); $last }
                }
                function Get-FanTable([int]$speed, [int]$at) {
                    $warm = [Math]::Max($speed, {{ClawFans.Slowest}})
                    @($speed, $speed, $warm, $warm, [Math]::Max($warm, $factory[$at + 4] - 20), [Math]::Max($warm, $factory[$at + 5] - 10))
                }
                # Getting warmer counts sooner than getting cooler, a short peak hardly at all, and above 90 °C it is never far behind.
                function Get-Smooth($before, [double]$t, [double]$seconds) {
                    if ($null -eq $before) { return $t }
                    $time = $(if ($t -gt $before) { 6.0 } else { 16.0 })
                    $next = $before + ($t - $before) * (1 - [Math]::Exp(-$seconds / $time))
                    if ($t -ge 90) { $next = [Math]::Max($next, $t - 10) }
                    $next
                }
                function Get-FanSpeed([int[]]$points, [double]$t, [DateTime]$now) {
                    $lastOff = -1
                    for ($i = 0; $i -lt 6; $i++) { if ($points[$i] -eq 0) { $lastOff = $i } }
                    if ($lastOff -lt 0) { return (Get-CurveSpeed $points $t) }
                    $edge = $degrees[$lastOff]
                    # Off only after 20 s below the point, on as soon as it is passed: no on and off in between.
                    if ($t -gt $edge) { $script:coolSince = $null; return (Get-CurveSpeed $points $t) }
                    if ($script:asked -eq 0) { return 0 }
                    if ($t -gt $edge - 3) { $script:coolSince = $null; return {{ClawFans.Slowest}} }
                    if ($null -eq $script:coolSince) { $script:coolSince = $now }
                    if (($now - $script:coolSince).TotalSeconds -ge 20) { 0 } else { {{ClawFans.Slowest}} }
                }
                function Step-Fans([DateTime]$now) {
                    if ($script:paused) { return }
                    $passed = ($now - $script:tickAt).TotalSeconds
                    # The clock was set back: every time kept here lies ahead now.
                    if ($passed -lt 0) { $script:tickAt = $script:retryAt = $script:lookAt = [DateTime]::MinValue; $script:coolSince = $null; return }
                    if (-not $script:curve) {
                        # A return to the firmware that didn't go through is tried again.
                        if ($script:taken -and $now -ge $script:retryAt) {
                            $script:tickAt = $now
                            $script:retryAt = $now.AddSeconds(30)
                            try { Restore-Fans } catch { }
                        }
                        return
                    }
                    if ($passed -lt 2 -or $now -lt $script:retryAt) { return }
                    $script:tickAt = $now
                    # The clock jumped: the device slept, and nobody knows what the firmware made of the limits.
                    if ($passed -gt 30 -and $passed -lt 1e8) { $script:has = $null; $script:smooth = $null }
                    try {
                        $t = Get-Heat
                        if ($null -eq $t) {
                            if (-not $script:taken) { $script:trouble = 'no-temperature' }
                            elseif (($now - $script:heatAt).TotalSeconds -gt 10) { $script:trouble = 'no-temperature'; Restore-Fans }
                            return
                        }
                        $script:heatAt = $now
                        if (-not $script:factory) { Read-Factory }
                        $points = @(Get-SafeCurve $script:curve)
                        $script:smooth = Get-Smooth $script:smooth $t ([Math]::Min($passed, 30))
                        $speed = [int](Get-FanSpeed $points $script:smooth $now)
                        # Less than three nobody hears, and the firmware is left in peace; now and then it is read back anyway.
                        $new = $null -eq $script:asked -or ($speed -eq 0) -ne ($script:asked -eq 0) -or [Math]::Abs($speed - $script:asked) -ge 3 -or ($speed -ge {{ClawFans.Fastest}} -and $script:asked -ne $speed)
                        if (-not $new -and $now -lt $script:lookAt) { return }
                        if ($new) { $script:asked = $speed }
                        $script:lookAt = $now.AddSeconds(10)
                        if (-not $script:taken) {
                            $mark = State-File 'claw-fans-taken.txt'
                            if ($mark) { Set-Content -LiteralPath $mark -Value 'taken' -Encoding ASCII }
                            $script:taken = $true
                        }
                        Set-FanBlock 1 (Get-FanTable $script:asked 0)
                        Set-FanBlock 2 (Get-FanTable $script:asked 7)
                        Set-FanControl $true
                        $script:trouble = ''
                    } catch {
                        $script:trouble = 'refused'
                        $script:retryAt = $now.AddSeconds(30)
                        try { Restore-Fans } catch { }
                    }
                }
                # A helper before this one may have been cut off with the fans in its hands.
                if (($home1) -and (Test-Path -LiteralPath (State-File 'claw-fans-taken.txt'))) {
                    try { Read-Factory; $taken = $true; Restore-Fans } catch { }
                }
                # ── Requests ──
                function Check([bool]$ok) { if (-not $ok) { throw 'bad request' } }
                function Answer([string]$line) {
                    if ($line.Length -gt {{LegionHelperProtocol.MaxLine}}) { return '0 error bad request' }
                    $all = @($line.Trim() -split ' ')
                    if ($all.Count -lt 2 -or $all[0] -notmatch '^\d{1,9}$') { return '0 error bad request' }
                    $id = $all[0]
                    $words = @($all[1..($all.Count - 1)])
                    $n = $words.Count
                    try {
                        $text = switch -CaseSensitive -Exact ($words[0]) {
                            'sensors' {
                                Check ($n -eq 1)
                                $turn = Read-Claw 'Get_Fan' 0
                                "ok sensors turn $(([int]$turn[0] -shl 8) -bor [int]$turn[1])"
                            }
                            'limits' {
                                Check ($n -eq 3 -and $words[1] -match '^\d{1,2}$' -and $words[2] -match '^\d{1,2}$')
                                Check ([int]$words[1] -ge $minWatts -and [int]$words[1] -le $maxWatts)
                                Check ([int]$words[2] -ge [int]$words[1] + $boostAbove -and [int]$words[2] -le $maxBoost)
                                Set-Limits ([int]$words[1]) ([int]$words[2])
                            }
                            'release' { Check ($n -eq 1); Clear-Limits; 'ok release' }
                            'fans' {
                                Check ($n -eq 2)
                                if ($words[1] -ceq 'auto') { $script:curve = $null; $script:trouble = ''; Restore-Fans }
                                else {
                                    Check ($words[1] -match '^\d{1,2}(,\d{1,2}){5}$')
                                    $speeds = @($words[1] -split ',' | ForEach-Object { [int]$_ })
                                    for ($i = 0; $i -lt 6; $i++) {
                                        Check ($speeds[$i] -eq 0 -or ($speeds[$i] -ge {{ClawFans.Slowest}} -and $speeds[$i] -le {{ClawFans.Fastest}}))
                                        if ($i -gt 0) { Check ($speeds[$i] -ge $speeds[$i - 1]) }
                                    }
                                    $script:curve = [int[]]$speeds
                                    $script:tickAt = $script:retryAt = $script:lookAt = [DateTime]::MinValue
                                    $script:asked = $null
                                    $script:trouble = ''
                                    Step-Fans ([DateTime]::UtcNow)
                                    if ($trouble) { throw "the fans stay with the firmware: $trouble" }
                                }
                                "ok fans to $($words[1])"
                            }
                            'charge' {
                                Check ($n -eq 1 -or ($n -eq 2 -and $words[1] -match '^\d{2,3}$'))
                                if ($n -eq 1) { $now = Get-Charge; "ok charge on $($now[0]) percent $($now[1])" }
                                else {
                                    $percent = [int]$words[1]
                                    Check ($percent -ge {{ClawCharge.Lowest}} -and $percent -le {{ClawCharge.Full}} -and $percent % {{ClawCharge.Step}} -eq 0)
                                    Set-Charge $percent
                                }
                            }
                            'wake' { Check ($n -eq 1); $script:paused = $false; $script:has = $null; $script:tickAt = [DateTime]::MinValue; 'ok wake' }
                            default { throw 'bad request' }
                        }
                        "$id $text"
                    } catch { "$id error $($_.Exception.Message -replace '[\r\n]+', ' ')" }
                }
                # ── The pipe ──
                try { if (-not (Get-Claw)) { exit 3 } } catch { exit 3 }
                $lastResume = [DateTime]::MinValue
                try { Register-WmiEvent -Query 'SELECT * FROM Win32_PowerManagementEvent' -SourceIdentifier 'ScarlettClawPower' } catch { }
                function Pending-Events {
                    foreach ($e in @(Get-Event -ErrorAction SilentlyContinue)) {
                        Remove-Event -EventIdentifier $e.EventIdentifier -ErrorAction SilentlyContinue
                        try {
                            if ($e.SourceIdentifier -ne 'ScarlettClawPower') { continue }
                            $type = [int]$e.SourceEventArgs.NewEvent.EventType
                            if ($type -eq 4) { $script:paused = $true; try { Restore-Fans } catch { } }
                            elseif ($type -eq 7 -or $type -eq 18) {
                                $script:paused = $false
                                $script:has = $null
                                if (([DateTime]::UtcNow - $script:lastResume).TotalSeconds -gt 10) { $script:lastResume = [DateTime]::UtcNow; 'event resume' }
                            }
                        } catch { }
                    }
                }
                {{HelperScripts.ShouldEnd}}
                {{HelperScripts.OpenPipe}}
                try {
                    {{HelperScripts.Serve(LegionHelperProtocol.Greeting + ClawHelperProtocol.Version, gone, FansTurn)}}
                } finally {
                    $curve = $null
                    try { Restore-Fans } catch { }
                    # The device goes back to its maker: so do the limits.
                    if ($self -and -not (Test-Path -LiteralPath $self)) { try { Clear-Limits } catch { } }
                }
                Unregister-Event -SourceIdentifier 'ScarlettClawPower' -ErrorAction SilentlyContinue
                $server.Dispose()
                exit 0
                """;
        }

        /// <summary>
        /// The handoff. To Scarlett: MSI Center M's service and start tasks are switched off (it stays installed, the buttons need a
        /// part of it) and the helper is put in place. Back to MSI: the helper gives fans and limits back and goes, MSI's return.
        /// </summary>
        internal static string ChangeScript(bool enabled, string user, string helperPath, string helperScript, string slotScript, string others = "")
        {
            string tasks = string.Join(",", Tasks.Select(t => $"'{t}'"));
            return $$"""
                $ErrorActionPreference = 'Stop'
                {{ServiceScripts.Setup(Services, Processes)}}
                $enable = {{(enabled ? "$true" : "$false")}}
                $helper = '{{Quote(helperPath)}}'
                $makerTasks = @(Get-ScheduledTask -TaskPath '\' -ErrorAction SilentlyContinue | Where-Object { @({{tasks}}) -contains $_.TaskName })
                $tasksBefore = @($makerTasks | Where-Object { $_.State -ne 'Disabled' } | ForEach-Object { $_.TaskName })
                # The helper that runs ends by itself when its file is gone or changed, and gives back first what it holds.
                function End-Helper {
                    if ((Get-ScheduledTask -TaskName '{{HelperTask}}' -ErrorAction SilentlyContinue).State -ne 'Running') { return }
                    $null = Wait-Until { (Get-ScheduledTask -TaskName '{{HelperTask}}' -ErrorAction SilentlyContinue).State -ne 'Running' } 8
                    Stop-ScheduledTask -TaskName '{{HelperTask}}' -ErrorAction SilentlyContinue
                }
                try {
                    if ($enable) {
                        $makerTasks | Enable-ScheduledTask | Out-Null
                        {{ServiceScripts.Start("MSI Center M did not start")}}
                        # Only once MSI's service runs again: otherwise the rollback leaves Scarlett working.
                        Remove-Item -LiteralPath $helper -Force -ErrorAction SilentlyContinue
                        End-Helper
                        Unregister-ScheduledTask -TaskName '{{HelperTask}}' -Confirm:$false -ErrorAction SilentlyContinue
                        foreach ($note in 'claw-limits-owner.txt', 'claw-fans-factory.txt', 'claw-fans-taken.txt') {
                            Remove-Item -LiteralPath (Join-Path (Split-Path $helper) $note) -Force -ErrorAction SilentlyContinue
                        }
                        $makerTasks | Where-Object { $_.TaskName -eq '{{Tasks[0]}}' } | Start-ScheduledTask -ErrorAction SilentlyContinue
                    } else {
                        $makerTasks | Disable-ScheduledTask | Out-Null
                        {{ServiceScripts.Stop}}
                        {{HelperScripts.WriteFile(helperScript)}}
                        End-Helper
                        {{HelperScripts.RegisterTask(HelperTask, user)}}
                    }
                    {{others}}
                } catch {
                    foreach ($task in $makerTasks) {
                        try { if ($tasksBefore -contains $task.TaskName) { $task | Enable-ScheduledTask | Out-Null } else { $task | Disable-ScheduledTask | Out-Null } } catch { }
                    }
                    {{ServiceScripts.Rollback}}
                    exit 1
                }
                # The Game Bar slot is a nicety: it can't undo the handoff.
                try { {{slotScript}} } catch { }
                Get-Process -Name GameBar -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
                exit 0
                """;
        }

        private static string Quote(string value) => value.Replace("'", "''");
    }
}
