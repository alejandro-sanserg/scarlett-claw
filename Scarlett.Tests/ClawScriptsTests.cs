using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>The scripts run as administrator on an MSI Claw: the helper's own functions with a firmware that only remembers, and the handoff.</summary>
    public sealed class ClawScriptsTests
    {
        private static ClawModel Ex => ClawModel.Models.Single(model => model.Id == "claw-8-ex");

        private const string Sid = "S-1-5-21-1111111111-2222222222-3333333333-1001";
        private static string Helper => ClawScripts.HelperScript(new ClawScripts.HelperSettings(
            ClawHelperProtocol.PipeName, Sid, ClawModel.MinWatts, Ex.MaxWatts, ClawModel.MaxBoost)).Replace("\r\n", "\n");

        /// <summary>The helper's own functions, between the firmware's interface and its pipe, run with stand-ins for both.</summary>
        private static string Run(string calls) => InFolder(root => Run(root, calls));

        private static T InFolder<T>(Func<string, T> test)
        {
            string root = Path.GetFullPath(Directory.CreateTempSubdirectory("scarlett-claw-").FullName);
            try { return test(root); }
            finally { Directory.Delete(root, recursive: true); }
        }

        /// <param name="before">What the firmware says when the helper starts, where it isn't the usual.</param>
        /// <param name="keepsFiles">The helper has its folder (the test's), as when it runs from its file; each call is a helper that starts anew.</param>
        private static string Run(string root, string calls, string before = "", bool keepsFiles = false)
        {
            string helper = Helper;
            int from = helper.IndexOf("function Test-Taken(", StringComparison.Ordinal), to = helper.IndexOf("try { if (-not (Get-Claw))", StringComparison.Ordinal);
            Assert.True(from > 0 && to > from);
            string body = Regex.Replace(helper[from..to], @"function Get-Heat \{\n.*?\n\}\n", "", RegexOptions.Singleline);
            Assert.DoesNotContain("PerformanceCounter", body);
            var settings = helper.Split('\n').Where(line => Regex.IsMatch(line, @"^\$(minWatts|maxWatts|maxBoost|boostAbove|home1) = "));
            const string stubs = """
                $global:log = @()
                $global:heatNow = 50
                $global:said = @{
                    'Get_AP 0' = @(0, 0, 0x81, 0, 0, 0, 0, 0); 'Get_AP 1' = @(0, 0, 0, 0, 0, 0, 0, 0); 'Get_Data 215' = @(0xE4, 0, 0, 0, 0, 0, 0, 0)
                    'Get_Fan 0' = @(0, 181, 0, 0, 0, 0, 0, 0)
                    'Get_Fan 1' = @(7, 60, 64, 68, 74, 80, 84, 94); 'Get_Fan 2' = @(9, 60, 64, 68, 74, 80, 84, 94)
                }
                function Read-Claw([string]$method, [int]$block) { , [byte[]]$global:said["$method $block"] }
                $global:refused = @()
                function Write-Claw([string]$method, [int]$block, [byte[]]$values) {
                    if ($global:refused -contains $block) { throw "the firmware refused $method $block" }
                    $global:log += "$block=$($values -join ',')"
                    if ($method -eq 'Set_Fan') { $global:said["Get_Fan $block"] = $values }
                    if ($block -eq 210) { $global:said['Get_AP 0'] = @(0, 0, $values[0], 0, 0, 0, 0, 0) }
                    if ($block -eq 212) { $global:said['Get_AP 1'] = @($values[0], 0, 0, 0, 0, 0, 0, 0) }
                    if ($block -eq 215) { $global:said['Get_Data 215'] = @($values[0], 0, 0, 0, 0, 0, 0, 0) }
                }
                function Get-Heat { $global:heatNow }
                function Start-Sleep([int]$Milliseconds) { }
                function Said { "$($global:log -join ' ')"; $global:log = @() }
                """;
            string start = string.Join("\n", settings) + "\n" + (keepsFiles ? $"$home1 = '{root.Replace("'", "''")}'\n" : "") + before + "\n";
            var (code, output) = HarmlessScript.Run(root, start + body + "\n" + calls, stubs);
            Assert.True(code == 0, output);
            return output.Replace("\r\n", "\n").Trim();
        }

        [FactOnWindows]
        public void TheLimitsNeverCrossAndGoBackToTheFirmware() => Assert.Equal(string.Join("\n",
            "1 ok limits steady 17 boost 25 owner 129", "210=198 80=8 81=25 80=17",  // taken over, up from the lowest
            "2 ok limits steady 30 boost 40 owner 198", "81=40 80=30",               // up: the boost first
            "3 ok limits steady 10 boost 15 owner 198", "80=10 81=15",               // down: the boost last
            "4 ok limits steady 10 boost 15 owner 198", "",                          // nothing new, nothing written
            "80=10 81=12",                                                           // Scarlett is gone: no boost
            "5 ok release", "81=19 80=17 210=129",
            "6 error the firmware does not say who sets the limits"),
            Run("""
                Answer '1 limits 17 25'; Said
                Answer '2 limits 30 40'; Said
                Answer '3 limits 10 15'; Said
                Answer '4 limits 10 15'; Said
                Take-BoostOff; Said
                Answer '5 release'; Said
                $global:said['Get_AP 0'] = @(0, 0, 1, 0, 0, 0, 0, 0)
                Answer '6 limits 17 25'; Said
                """));

        [FactOnWindows]
        public void TheHelperRefusesWhatIsNotOnItsList()
        {
            string[] bad = { "limits 7 20", "limits 36 45", "limits 17 18", "limits 30 46", "limits 17", "limits 17 25 25", "fans 0,0,40,40,94,95", "fans 0,0,30,40,94,94",
                "fans 0,0,60,40,94,94", "fans 0,0,40,40,94", "charge 55", "charge 82", "charge 105", "set 80 45", "LIMITS 17 25", "version", "state", "quit", "limits 17 25; exit" };
            string output = Run(string.Join("\n", bad.Select((request, i) => $"Answer '{i} {request}'")) + "\nAnswer 'charge'\nAnswer 'x charge'\nSaid");
            Assert.Equal(string.Join("\n", bad.Select((_, i) => $"{i} error bad request")) + "\n0 error bad request\n0 error bad request", output);
        }

        [FactOnWindows]
        public void TheChargeLimitIsReadBackAndTakenOff() => Assert.Equal(string.Join("\n",
            "1 ok charge on 1 percent 100", "2 ok charge on 1 percent 80 was 100", "215=208", "3 ok charge on 0 percent 80 was 80", "215=80"),
            Run("Answer '1 charge'\nAnswer '2 charge 80'; Said\nAnswer '3 charge 100'; Said"));

        [FactOnWindows]
        public void TheFansFollowTheChipAndGoBackAsTheyWere()
        {
            string output = Run("""
                Answer '1 fans 0,0,40,52,75,94'; Said
                $at = $tickAt
                function Drive([int]$from, [int]$to, [double]$heat) {
                    $global:heatNow = $heat
                    for ($s = $from; $s -lt $to; $s += 2) { Step-Fans $at.AddSeconds($s) }
                    "at $heat asked $asked block $($global:said['Get_Fan 1'] -join ',')"
                }
                Drive 2 60 50
                Drive 60 200 95
                Drive 200 202 40
                Drive 202 400 40
                $global:log = @()
                Answer '2 fans auto'
                "$($global:said['Get_Fan 1'] -join ',') $($global:said['Get_Fan 2'] -join ',') by $($global:said['Get_AP 1'][0])"
                """);
            var lines = output.Split('\n');
            Assert.Equal("1 ok fans to 0,0,40,52,75,94", lines[0]);
            // The first and the last byte are the firmware's own and go back as they came.
            Assert.StartsWith("1=7,40,40,40,40,60,74,94 2=9,40,40,40,40,60,74,94 212=128", lines[1]);
            Assert.StartsWith("at 50 asked 0 block 7,0,0,40,40,60,74,94", lines[2]); // off when cool, and still a net below
            Assert.StartsWith("at 95 asked 94 block 7,94,94,94,94,94,94,94", lines[3]);
            Assert.DoesNotContain("asked 0", lines[4]);                               // no sudden stop
            Assert.StartsWith("at 40 asked 0", lines[5]);
            Assert.Equal("2 ok fans to auto", lines[6]);
            Assert.Equal("7,60,64,68,74,80,84,94 9,60,64,68,74,80,84,94 by 0", lines[7]);
        }

        [FactOnWindows]
        public void AHotChipIsCooledWhateverTheCurveSays() =>
            Assert.EndsWith("94", Run("Answer '1 fans 0,0,40,40,40,40'\n$global:heatNow = 97\n$at = $tickAt\nfor ($s = 2; $s -lt 60; $s += 2) { Step-Fans $at.AddSeconds($s) }\n\"$asked\""));

        [FactOnWindows]
        public void PowerShellAcceptsEveryScript()
        {
            const string slot = "if ($true) { Set-ItemProperty 'HKLM:\\SOFTWARE\\Example' Name 'value' }", path = @"C:\Program Files\Scarlett\claw-power.ps1";
            foreach (string script in new[] { Helper, ClawScripts.ChangeScript(false, @"HANDHELD\O'Brien", path, Helper, slot), ClawScripts.ChangeScript(true, "user", path, Helper, slot) })
                Assert.Equal("", HarmlessScript.ParseErrors(script));
        }

        [Fact]
        public void TheHelpersFirstLineSaysItsVersion() =>
            Assert.Equal(ClawHelperProtocol.Version, LegionHelperProtocol.VersionOf(Helper.Split('\n')[0]));

        [Fact]
        public void OnlyTheKnownBlocksAreEverWritten()
        {
            var written = Regex.Matches(Helper, @"Write-Claw '(\w+)' (\S+)").Select(m => m.Groups[1].Value + " " + m.Groups[2].Value).Distinct().OrderBy(s => s, StringComparer.Ordinal);
            Assert.Equal(new[] { "Set_Data 210", "Set_Data 212", "Set_Data 215", "Set_Data 80", "Set_Data 81", "Set_Fan $fan" }, written);
        }

        /// <summary>The first limits go in from the lowest up. A boost the firmware refuses then must not leave the chip there.</summary>
        [FactOnWindows]
        public void ARefusedBoostDoesNotLeaveTheChipAtTheLowestLimit() => Assert.Equal(string.Join("\n",
            "1 error the firmware refused Set_Data 81", "210=198 80=8 80=17"),
            Run("$global:refused = @(81)\nAnswer '1 limits 17 25'; Said"));

        [FactOnWindows]
        public void WhoDecidedBeforeDecidesAgainAfterTheHelperStartedAnew() => InFolder(root =>
        {
            Assert.Equal("1 ok limits steady 17 boost 25 owner 129", Run(root, "Answer '1 limits 17 25'", keepsFiles: true));
            const string ours = "$global:said['Get_AP 0'] = @(0, 0, 198, 0, 0, 0, 0, 0)";
            Assert.Equal("2 ok release\n80=8 81=19 80=17 210=129", Run(root, "Answer '2 release'; Said", ours, keepsFiles: true));
            // Given back: nothing is left to give back.
            Assert.Equal("3 ok release", Run(root, "Answer '3 release'; Said", keepsFiles: true));
            return true;
        });

        [FactOnWindows]
        public void AfterASleepTheLimitsAreWrittenAgain() => Assert.Equal(string.Join("\n",
            "1 ok limits steady 17 boost 25 owner 129", "2 ok wake", "3 ok limits steady 17 boost 25 owner 198", "80=8 81=25 80=17"),
            Run("Answer '1 limits 17 25'; $null = Said\nAnswer '2 wake'\nAnswer '3 limits 17 25'; Said"));

        /// <summary>A helper that was cut off leaves its own speeds in the firmware. The next one puts the firmware's back before anything else.</summary>
        [FactOnWindows]
        public void FansLeftBehindByACutOffHelperGoBackAtTheNextStart() => InFolder(root =>
        {
            Assert.Equal("1 ok fans to 0,0,40,52,75,94", Run(root, "Answer '1 fans 0,0,40,52,75,94'", keepsFiles: true));
            const string left = """
                $global:said['Get_Fan 1'] = @(7, 94, 94, 94, 94, 94, 94, 94); $global:said['Get_Fan 2'] = @(9, 94, 94, 94, 94, 94, 94, 94)
                $global:said['Get_AP 1'] = @(128, 0, 0, 0, 0, 0, 0, 0)
                """;
            Assert.Equal("1=7,60,64,68,74,80,84,94 2=9,60,64,68,74,80,84,94 212=0", Run(root, "Said", left, keepsFiles: true));
            Assert.False(File.Exists(Path.Combine(root, "claw-fans-taken.txt")));
            return true;
        });

        [FactOnWindows]
        public void WithoutATemperatureTheFansStayWithTheFirmware() => Assert.Equal(
            "1 error the fans stay with the firmware: no-temperature", Run("$global:heatNow = $null\nAnswer '1 fans 0,0,40,52,75,94'; Said"));

        /// <summary>MSI Center M is ended while its own fan curve may still hold: it is switched off first, and the fans can be taken.</summary>
        [FactOnWindows]
        public void FansMsiLeftUnderItsControlCanBeTaken() => Assert.StartsWith(
            "1 ok fans to 0,0,40,52,75,94\n212=0 1=7,", Run("$global:said['Get_AP 1'] = @(128, 0, 0, 0, 0, 0, 0, 0)\nAnswer '1 fans 0,0,40,52,75,94'; Said"));

        [Fact]
        public void HandingBackKeepsTheHelperUntilMsiRunsAgain()
        {
            string on = ClawScripts.ChangeScript(true, "user", @"C:\Program Files\Scarlett\claw-power.ps1", "", "");
            int At(string text) { int at = on.IndexOf(text, StringComparison.Ordinal); Assert.True(at > 0, text); return at; }
            int started = At("throw 'MSI Center M did not start'"), file = At("Remove-Item -LiteralPath $helper"), ended = At("\n        End-Helper"),
                task = At("Unregister-ScheduledTask -TaskName 'ScarlettClawPower'"), notes = At("'claw-limits-owner.txt'"), server = At("Start-ScheduledTask");
            // Otherwise the rollback couldn't leave Scarlett working. The helper gives fans and limits back as it ends, before its notes go and MSI's program sets its own.
            Assert.True(started < file && file < ended && ended < task && task < notes && notes < server);
            Assert.Contains("exit 1", on[At("} catch {")..]);
        }

        /// <summary>The firmware said no to Automatic once: it is asked again, and nobody has to choose it twice.</summary>
        [FactOnWindows]
        public void AReturnToAutomaticThatFailedIsTriedAgain() => Assert.Equal(string.Join("\n",
            "2 error the firmware refused Set_Fan 2", "again: 2=9,60,64,68,74,80,84,94", "and then:"),
            Run("""
                $null = Answer '1 fans 0,0,40,52,75,94'; $null = Said
                $global:refused = @(2); Answer '2 fans auto'; $null = Said; $global:refused = @()
                $from = [DateTime]::UtcNow
                Step-Fans $from; "again: $(Said)"
                Step-Fans $from.AddSeconds(40); "and then: $(Said)".Trim()
                """));

        [FactOnWindows]
        public void AClockSetBackDoesNotStopTheFans() => Assert.Equal("back: True", Run("""
                $null = Answer '1 fans 0,0,40,52,75,94'; $null = Said
                $global:heatNow = 95
                $back = [DateTime]::UtcNow.AddSeconds(-10800)
                Step-Fans $back; Step-Fans $back.AddSeconds(3); Step-Fans $back.AddSeconds(6)
                "back: $((Said) -ne '')"
                """));
    }
}
