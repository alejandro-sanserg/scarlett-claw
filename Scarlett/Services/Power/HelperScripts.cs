using System.Text.RegularExpressions;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// What the elevated helpers have in common, whichever maker's firmware they write (<see cref="LegionScripts"/>,
    /// <see cref="ClawScripts"/>): the pipe only the signed-in user can open, the loop that answers on it, when a helper
    /// ends, and the task that starts it. Shared so the two can't drift apart.
    /// </summary>
    internal static class HelperScripts
    {
        /// <summary>A user SID as Windows writes it: the only thing ever put into a helper as the pipe's user.</summary>
        internal static bool ValidSid(string sid) => Regex.IsMatch(sid, @"^S-1-5-21(-\d{1,10}){3,6}$");

        /// <summary>A pipe's name, safe inside the script.</summary>
        internal static bool ValidPipeName(string name) => Regex.IsMatch(name, "^[A-Za-z0-9]{1,64}$");

        /// <summary>Should-End, with $quit and $checked. Uses $self (the helper's own file) and $stamp (when it was written).</summary>
        internal const string ShouldEnd = """
            # Ends when asked to, or when the handoff renewed or removed this file.
            $quit = $false
            $checked = [DateTime]::UtcNow
            function Should-End {
                if ($script:quit) { return $true }
                if (([DateTime]::UtcNow - $script:checked).TotalSeconds -lt 2) { return $false }
                $script:checked = [DateTime]::UtcNow
                if (-not $self) { return $false }
                if (-not (Test-Path -LiteralPath $self)) { return $true }
                (Get-Item -LiteralPath $self).LastWriteTimeUtc -ne $stamp
            }
            """;

        /// <summary>
        /// The pipe ($server), for SYSTEM, administrators and $userSid, never the network, owned by administrators. Exit
        /// code 2 when another helper has it.
        /// </summary>
        internal const string OpenPipe = """
            function Rule([string]$sid, [string]$rights, [string]$type) {
                New-Object System.IO.Pipes.PipeAccessRule((New-Object System.Security.Principal.SecurityIdentifier($sid)),
                    [System.IO.Pipes.PipeAccessRights]$rights, [System.Security.AccessControl.AccessControlType]$type)
            }
            $security = New-Object System.IO.Pipes.PipeSecurity
            $security.AddAccessRule((Rule 'S-1-5-2' 'FullControl' 'Deny'))
            $security.AddAccessRule((Rule 'S-1-5-18' 'FullControl' 'Allow'))
            $security.AddAccessRule((Rule 'S-1-5-32-544' 'FullControl' 'Allow'))
            $security.AddAccessRule((Rule $userSid 'ReadWrite, Synchronize' 'Allow'))
            $security.SetOwner((New-Object System.Security.Principal.SecurityIdentifier('S-1-5-32-544')))
            try {
                $server = New-Object System.IO.Pipes.NamedPipeServerStream($pipeName, [System.IO.Pipes.PipeDirection]::InOut, 1,
                    [System.IO.Pipes.PipeTransmissionMode]::Byte, [System.IO.Pipes.PipeOptions]::Asynchronous, 4096, 4096, $security)
            } catch { exit 2 }
            """;

        /// <summary>
        /// Greets each client, answers its lines (the helper's own Answer) and passes on what Pending-Events says, until
        /// Should-End or $idleSeconds without a client.
        /// </summary>
        /// <param name="greeting">The first line a client gets.</param>
        /// <param name="alone">Run twice a second while no client is there; $idleSince is when the last one left.</param>
        /// <param name="connected">Run ten times a second while one is.</param>
        internal static string Serve(string greeting, string alone, string connected = "") => $$"""
            $utf8 = New-Object System.Text.UTF8Encoding($false)
            $idleSince = [DateTime]::UtcNow
            while (-not $quit) {
                $connect = $server.WaitForConnectionAsync()
                while (-not $connect.Wait(500)) {
                    $null = @(Pending-Events)
                    {{alone}}
                    if (([DateTime]::UtcNow - $idleSince).TotalSeconds -ge $idleSeconds -or (Should-End)) {
                        if (-not $connect.IsCompleted) { $quit = $true; break }
                    }
                }
                if ($quit) { break }
                $reader = New-Object System.IO.StreamReader($server, $utf8, $false, 1024, $true)
                $writer = New-Object System.IO.StreamWriter($server, $utf8, 1024, $true)
                $writer.AutoFlush = $true
                $writer.NewLine = "`n"
                try {
                    $writer.WriteLine('{{greeting}}')
                    $read = $reader.ReadLineAsync()
                    while ($true) {
                        if ($read.Wait(100)) {
                            $line = $read.Result
                            if ($null -eq $line) { break }
                            $writer.WriteLine((Answer $line))
                            if ($quit) { break }
                            $read = $reader.ReadLineAsync()
                        }
                        {{connected}}
                        foreach ($note in @(Pending-Events)) { $writer.WriteLine($note) }
                        if (Should-End) { $quit = $true; break }
                    }
                } catch { }
                try { $server.Disconnect() } catch { }
                $idleSince = [DateTime]::UtcNow
            }
            """;

        /// <summary>The part of a handoff that writes the helper to $helper, where only administrators can write.</summary>
        internal static string WriteFile(string helperScript) => $$"""
            New-Item -ItemType Directory -Force (Split-Path $helper) | Out-Null
            Set-Content -LiteralPath $helper -Encoding UTF8 -Value @'
            {{helperScript}}
            '@
            """;

        /// <summary>The task that starts $helper elevated for <paramref name="user"/>, without a prompt, when Scarlett asks.</summary>
        internal static string RegisterTask(string task, string user) => $$"""
            # conhost --headless: no console window flashes over the game when the helper starts.
            $action = New-ScheduledTaskAction -Execute 'conhost.exe' -Argument "--headless powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$helper`""
            $principal = New-ScheduledTaskPrincipal -UserId '{{user.Replace("'", "''")}}' -LogonType Interactive -RunLevel Highest
            # The helper stays running while Scarlett is (it ends by itself a minute after Scarlett): no time limit,
            # and a start while it runs is ignored. Priority 4 is normal CPU, I/O and memory priority; the default,
            # 7, is below normal for all three, and a game at a low power limit then starves the helper.
            $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew -ExecutionTimeLimit ([TimeSpan]::Zero) -Priority 4
            Register-ScheduledTask -TaskName '{{task}}' -Action $action -Principal $principal -Settings $settings -Force | Out-Null
            """;
    }
}
