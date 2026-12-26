# Installs the package in the Visual Studio of this machine, opens a solution with TalosStep and writes what happened, with pictures.
# visual-studio.ps1 -Package <file.vsix> -Year 2022 -Output <folder>. It says what it saw, and it decides nothing about release-checks.json.
param([Parameter(Mandatory)][string]$Package, [Parameter(Mandatory)][string]$Year, [Parameter(Mandatory)][string]$Output)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force $Output | Out-Null
$Output = (Resolve-Path $Output).Path
$Package = (Resolve-Path $Package).Path
$major = @{ '2022' = '17'; '2026' = '18' }[$Year]
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
Add-Type -Namespace Native -Name Ole -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("ole32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] public static extern int CLSIDFromProgID(string name, out System.Guid id);
[System.Runtime.InteropServices.DllImport("oleaut32.dll")] public static extern int GetActiveObject(ref System.Guid id, System.IntPtr reserved, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.IUnknown)] out object found);
'@
$automation = [System.Windows.Automation.AutomationElement]
$scope = [System.Windows.Automation.TreeScope]
$report = Join-Path $Output 'report.txt'
$script:failed = 0

function Say([string]$text) { $line = "$([DateTime]::UtcNow.ToString('HH:mm:ss')) $text"; Write-Host $line; Add-Content $report $line }
function Check([string]$name, [bool]$passed, [string]$detail = '') {
    if (!$passed) { $script:failed++ }
    Say "$(if ($passed) { 'PASSED' } else { 'FAILED' }) $name$(if ($detail) { ": $detail" })"
}
function Picture([string]$name) {
    try {
        $area = [System.Windows.Forms.SystemInformation]::VirtualScreen
        $image = [System.Drawing.Bitmap]::new($area.Width, $area.Height)
        $graphics = [System.Drawing.Graphics]::FromImage($image)
        $graphics.CopyFromScreen($area.Location, [System.Drawing.Point]::Empty, $area.Size)
        $image.Save((Join-Path $Output "$name.png"))
        $graphics.Dispose(); $image.Dispose()
    } catch { Say "No picture $name`: $($_.Exception.Message)" }
}
function Windows-Of([int]$id) {
    $same = [System.Windows.Automation.PropertyCondition]::new($automation::ProcessIdProperty, $id)
    @($automation::RootElement.FindAll($scope::Children, $same))
}
function Find-Named($parent, [string]$name, $type) {
    $condition = [System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new($automation::NameProperty, $name),
        [System.Windows.Automation.PropertyCondition]::new($automation::ControlTypeProperty, $type))
    $parent.FindFirst($scope::Descendants, $condition)
}
function Press($element) {
    $pattern = $null
    if ($element.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) { $pattern.Invoke() } else { $element.SetFocus(); [System.Windows.Forms.SendKeys]::SendWait('{ENTER}') }
}
function Texts($element) {
    @($element.FindAll($scope::Descendants, [System.Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $_.Current.Name } | Where-Object { $_ } | Select-Object -Unique)
}
function Get-Dte {
    $id = [Guid]::Empty; $found = $null
    if ([Native.Ole]::CLSIDFromProgID("VisualStudio.DTE.$major.0", [ref]$id) -ne 0) { return $null }
    if ([Native.Ole]::GetActiveObject([ref]$id, [IntPtr]::Zero, [ref]$found) -ne 0) { return $null }
    $found
}
function Helpers { @(Get-CimInstance Win32_Process | Where-Object { $_.CommandLine -like '*TalosStep.Ide.*' -and $_.ProcessId -ne $PID }) }

$studio = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -version "[$major.0,$([int]$major + 1).0)" -format json | ConvertFrom-Json | Select-Object -First 1
if (!$studio) { throw "Visual Studio $Year is not on this machine." }
Say "Visual Studio $($studio.catalog.productDisplayVersion) $($studio.productId), $([Environment]::OSVersion.VersionString), package SHA-256 $((Get-FileHash $Package).Hash)"
Say "Interactive: $([Environment]::UserInteractive), screen $([System.Windows.Forms.SystemInformation]::VirtualScreen)"

# 1. Install
$log = "TalosStep-install-$Year.log"
$installer = Join-Path $studio.installationPath 'Common7\IDE\VSIXInstaller.exe'
$install = Start-Process $installer -ArgumentList '/quiet', "/instanceIds:$($studio.instanceId)", "/logFile:$log", "`"$Package`"" -PassThru
$ended = $install.WaitForExit(600000)
Copy-Item (Join-Path $env:TEMP $log) (Join-Path $Output 'install.log') -ErrorAction SilentlyContinue
Check 'The package installs' ($ended -and $install.ExitCode -eq 0) "exit code $(if ($ended) { $install.ExitCode } else { 'none after 10 minutes' })"
$found = @(Get-ChildItem "$env:LOCALAPPDATA\Microsoft\VisualStudio", (Join-Path $studio.installationPath 'Common7\IDE\Extensions') -Recurse -Filter 'TalosStep.VisualStudio*.dll' -ErrorAction SilentlyContinue)
Check 'The files of the extension are on the disk' ($found.Count -gt 0) ($found | Select-Object -First 1).DirectoryName

# 2. A solution with the public packages and fictional data
$trial = Join-Path $env:RUNNER_TEMP 'Trial'
New-Item -ItemType Directory -Force $trial | Out-Null
Push-Location $trial
dotnet new install TalosStep.Templates@0.2.0 | Out-Host
dotnet new talosstep-uitest -n Trial.UiTests -o Trial.UiTests | Out-Host
dotnet new sln -n Trial --format sln | Out-Host
dotnet sln Trial.sln add Trial.UiTests | Out-Host
dotnet build Trial.sln | Out-Host
Check 'The trial solution builds outside Visual Studio' ($LASTEXITCODE -eq 0)
Pop-Location

# 3. Open it
$activity = Join-Path $Output 'activity.xml'
$program = Start-Process (Join-Path $studio.installationPath 'Common7\IDE\devenv.exe') -ArgumentList "`"$trial\Trial.sln`"", '/NoSplash', '/Log', "`"$activity`"" -PassThru
$skip = 'Skip this for now.', 'Skip this for now', 'Not now, maybe later.', 'Skip and add accounts later.', 'Start Visual Studio', 'Trust and Continue', 'Continue without signing in'
$dte = $null; $menu = $null; $seen = @{}
$limit = [DateTime]::UtcNow.AddMinutes(8)
while ([DateTime]::UtcNow -lt $limit -and !$program.HasExited -and !$menu) {
    Start-Sleep 5
    foreach ($window in Windows-Of $program.Id) {
        try {
            $title = "$($window.Current.Name) [$($window.Current.ClassName)]"
            if (!$seen[$title]) { $seen[$title] = $true; Say "Window: $title"; Picture "open-$($seen.Count)" }
            foreach ($name in $skip) {
                foreach ($type in [System.Windows.Automation.ControlType]::Button, [System.Windows.Automation.ControlType]::Hyperlink) {
                    $button = Find-Named $window $name $type
                    if ($button) { Say "Press: $name"; Press $button; Start-Sleep 3 }
                }
            }
            $menu = Find-Named $window 'TalosStep' ([System.Windows.Automation.ControlType]::MenuItem)
            if ($menu) { $main = $window; break }
        } catch { Say "While opening: $($_.Exception.Message)" }
    }
}
Picture 'opened'
Check 'Visual Studio opens and keeps running' (!$program.HasExited)
Check 'The TalosStep menu is in the main window' ([bool]$menu)
try { $dte = Get-Dte; if ($dte) { Say "Solution: $($dte.Solution.FullName), $($dte.Solution.Projects.Count) project(s)" } else { Say 'No automation object.' } } catch { Say "Automation: $($_.Exception.Message)" }
Say "Helper processes before the first command: $((Helpers).Count)"

# 4. About TalosStep starts the helper process and shows four versions
if ($menu) {
    try {
        $menu.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        Start-Sleep 3
        Picture 'menu'
        $items = @($automation::RootElement.FindAll($scope::Descendants, [System.Windows.Automation.AndCondition]::new(
            [System.Windows.Automation.PropertyCondition]::new($automation::ProcessIdProperty, $program.Id),
            [System.Windows.Automation.PropertyCondition]::new($automation::ControlTypeProperty, [System.Windows.Automation.ControlType]::MenuItem))) | ForEach-Object { $_.Current.Name })
        Say "Menu items: $($items -join ' | ')"
        $about = Find-Named $automation::RootElement 'About TalosStep' ([System.Windows.Automation.ControlType]::MenuItem)
        Check 'The menu has About TalosStep' ([bool]$about)
        if ($about) {
            Press $about
            $answer = @()
            for ($i = 0; $i -lt 24 -and !$answer; $i++) {
                Start-Sleep 5
                $answer = @(Windows-Of $program.Id | ForEach-Object { Texts $_ } | Where-Object { $_ -match '\.NET 10|SDK' })
            }
            Picture 'about'
            $answer | ForEach-Object { Say "About: $_" }
            Check 'About TalosStep shows the versions' ($answer.Count -gt 0)
            Helpers | ForEach-Object { Say "Helper: $($_.CommandLine)" }
            Check 'The helper process runs' ((Helpers).Count -gt 0)
            [System.Windows.Forms.SendKeys]::SendWait('{ESC}')
        }
    } catch { Check 'The menu works' $false $_.Exception.Message; Picture 'menu-error' }
}

# 5. A feature file and the list of cases
if ($dte) {
    try {
        $feature = Get-ChildItem $trial -Recurse -Filter '*.feature' | Where-Object FullName -NotMatch '\\(bin|obj)\\' | Select-Object -First 1
        $null = $dte.ItemOperations.OpenFile($feature.FullName)
        Start-Sleep 25
        Picture 'feature'
        Check 'A feature file opens' ($dte.ActiveDocument.Name -eq $feature.Name) $dte.ActiveDocument.Name
        Helpers | ForEach-Object { Say "Helper: $($_.CommandLine)" }
    } catch { Check 'A feature file opens' $false $_.Exception.Message }
}
if ($menu) {
    try {
        $menu = Find-Named $main 'TalosStep' ([System.Windows.Automation.ControlType]::MenuItem)
        $menu.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        Start-Sleep 2
        Press (Find-Named $automation::RootElement 'Cases' ([System.Windows.Automation.ControlType]::MenuItem))
        Start-Sleep 25
        Picture 'cases'
        $cases = @(Texts $main | Where-Object { $_ -match 'SAMPLE-00' })
        Check 'The list shows the cases of the solution' ($cases.Count -gt 0) ($cases -join ' | ')
    } catch { Check 'The list of cases opens' $false $_.Exception.Message; Picture 'cases-error' }
}

# 6. What Visual Studio wrote about the extension
if (Test-Path $activity) {
    Copy-Item $activity (Join-Path $Output 'activity-copy.xml') -ErrorAction SilentlyContinue
    try {
        ([xml](Get-Content $activity -Raw)).activity.entry | Where-Object { $_.type -eq 'Error' -or "$($_.description)" -match 'TalosStep' } | Select-Object -First 40 | ForEach-Object { Say "Activity $($_.type): $($_.source) $($_.description)" }
    } catch { Say "The activity log was not read: $($_.Exception.Message)" }
}
if (!$program.HasExited) { $null = $program.CloseMainWindow(); if (!$program.WaitForExit(60000)) { Say 'Visual Studio did not close by itself.'; $program.Kill($true) } }
Start-Sleep 5
Check 'No helper process stays after Visual Studio closes' ((Helpers).Count -eq 0)
Say "$script:failed check(s) failed"
exit [Math]::Min($script:failed, 1)
