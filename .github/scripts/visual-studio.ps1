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

function Close-Extras {
    # The first start shows a sign-in page and tips over the window. They are not part of the test.
    foreach ($window in Windows-Of $program.Id) {
        foreach ($name in $skip) {
            foreach ($type in [System.Windows.Automation.ControlType]::Button, [System.Windows.Automation.ControlType]::Hyperlink) {
                $button = Find-Named $window $name $type
                if ($button) { Say "Press: $name"; try { Press $button } catch { }; Start-Sleep 2 }
            }
        }
        if ($window.Current.Name -match '^Sign in') { try { $window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close() } catch { } }
    }
}
function Choose([string]$name) {
    # Another window can take the focus and close the menu, so this tries again.
    for ($try = 1; $try -le 5; $try++) {
        try {
            Close-Extras
            $menu = $null
            foreach ($window in Windows-Of $program.Id) { if (!$menu) { $menu = Find-Named $window 'TalosStep' ([System.Windows.Automation.ControlType]::MenuItem) } }
            $menu.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
            Start-Sleep 2
            foreach ($window in Windows-Of $program.Id) {
                $item = Find-Named $window $name ([System.Windows.Automation.ControlType]::MenuItem)
                if ($item) { if ($name -eq 'About TalosStep') { Picture 'menu' }; Press $item; return $true }
            }
        } catch { Say "Menu, try $try`: $($_.Exception.Message)" }
        Start-Sleep 3
    }
    $false
}
function All-Texts { @(Windows-Of $program.Id | ForEach-Object { Texts $_ }) }

$studio = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -version "[$major.0,$([int]$major + 1).0)" -format json | ConvertFrom-Json | Select-Object -First 1
if (!$studio) { throw "Visual Studio $Year is not on this machine." }
Say "Visual Studio $($studio.catalog.productDisplayVersion) $($studio.productId), $([Environment]::OSVersion.VersionString), package SHA-256 $((Get-FileHash $Package).Hash)"
try { Set-DisplayResolution -Width 1600 -Height 900 -Force; Start-Sleep 3 } catch { Say "The size of the screen stays: $($_.Exception.Message)" }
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
dotnet new wpf -n Shop -o Shop | Out-Host
dotnet build Shop -c Release -o "$trial\ShopProgram" | Out-Host
$settings = Join-Path $trial 'Trial.UiTests\talosstep.json'
$json = Get-Content $settings -Raw | ConvertFrom-Json
$json.application = "$trial\ShopProgram\Shop.exe"
$json.mainWindow = 'MainWindow'
$json | ConvertTo-Json | Set-Content $settings
$added = Get-ChildItem (Join-Path $trial 'Trial.UiTests\Features') -Filter '*.feature' | Select-Object -First 1
# One kind of line ending in the whole file, or Visual Studio asks a question that stops everything.
$lines = @(Get-Content $added.FullName) + '', '  @SAMPLE-003', '  Scenario: Fail on purpose', '    Given the application is open', '    Then I see "This text does not exist"'
Set-Content $added.FullName $lines
dotnet new sln -n Trial --format sln | Out-Host
dotnet sln Trial.sln add Trial.UiTests | Out-Host
dotnet build Trial.sln | Out-Host
Check 'The trial solution builds outside Visual Studio' ($LASTEXITCODE -eq 0)
Pop-Location

# The documented way to run a .bat file before and after the application. A .bat by itself is refused before anything starts.
$scripts = Join-Path $env:RUNNER_TEMP 'With scripts'
New-Item -ItemType Directory -Force $scripts | Out-Null
Set-Content "$scripts\Before.bat" '@echo before> before.txt'
Set-Content "$scripts\After.bat" '@echo after> after.txt'
Push-Location $env:RUNNER_TEMP
dotnet new talosstep-uitest -n Scripts.UiTests -o Scripts.UiTests --lifecycle true --application "$trial\ShopProgram\Shop.exe" --windowTitle MainWindow | Out-Host
$setup = Join-Path $env:RUNNER_TEMP 'Scripts.UiTests\ApplicationSetup.cs'
$template = Get-Content $setup -Raw
function Run-Scripts([string]$before, [string]$after) {
    Remove-Item "$scripts\*.txt" -ErrorAction SilentlyContinue
    Set-Content $setup ($template -replace '// \.BeforeLaunch.*', ".BeforeLaunch(setup => setup.Run($before))" -replace '// \.AfterExit.*', ".AfterExit(after => after.Run($after))")
    $output = dotnet run --project Scripts.UiTests -- --filter 'TestCategory=SAMPLE-001' 2>&1 | Out-String
    Write-Host $output
    [pscustomobject]@{ Code = $LASTEXITCODE; Output = $output; Before = Test-Path "$scripts\before.txt"; After = Test-Path "$scripts\after.txt" }
}
$cmd = '@"C:\Windows\System32\cmd.exe", "/d", "/c", @"cd /d ' + $scripts + ' && call '
$result = Run-Scripts "$($cmd)Before.bat`"" "$($cmd)After.bat`""
Check 'A .bat file runs before and after the application through cmd.exe' ($result.Code -eq 0 -and $result.Before -and $result.After) "exit code $($result.Code), before $($result.Before), after $($result.After)"
$result = Run-Scripts "@`"$scripts\Before.bat`"" "@`"$scripts\After.bat`""
Check 'A .bat file by itself is refused with its reason in the output' ($result.Code -ne 0 -and !$result.Before -and $result.Output -match 'extension is not supported') "exit code $($result.Code), before $($result.Before)"
Pop-Location

# Visual Studio also shows the templates of dotnet new. Without this, the test could not tell that the extension brings its own.
dotnet new uninstall TalosStep.Templates | Out-Host
$others = dotnet new list talosstep 2>&1 | Out-String
Check 'Only the extension has the template' ($others -notmatch 'talosstep-uitest')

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
$answer = @()
if (Choose 'About TalosStep') {
    for ($i = 0; $i -lt 12 -and !$answer; $i++) {
        Start-Sleep 5
        $answer = @(All-Texts | Where-Object { $_ -match 'Helper process: ' })
    }
    Picture 'about'
}
$answer | ForEach-Object { Say "About: $($_ -replace '\r?\n', ' | ')" }
Check 'About TalosStep shows the helper process' ("$answer" -match 'Helper process: \d')
Check 'About TalosStep shows the version of Visual Studio' ("$answer" -match "Visual Studio: $major")
Check 'The helper process runs' ((Helpers).Count -gt 0)
foreach ($window in Windows-Of $program.Id) { $close = Find-Named $window 'Close' ([System.Windows.Automation.ControlType]::Button); if ($close -and $answer -and $window.Current.Name -eq 'TalosStep') { Press $close } }
[System.Windows.Forms.SendKeys]::SendWait('{ESC}')

# 5. A feature file
if ($dte) {
    try {
        $feature = Get-ChildItem $trial -Recurse -Filter '*.feature' | Where-Object FullName -NotMatch '\\(bin|obj)\\' | Select-Object -First 1
        $null = $dte.ItemOperations.OpenFile($feature.FullName)
        Start-Sleep 20
        Picture 'feature'
        Check 'A feature file opens' ($dte.ActiveDocument.Name -eq $feature.Name) $dte.ActiveDocument.Name
        $code = Join-Path $trial 'Trial.UiTests\StepDefinitions.cs'
        $null = $dte.ItemOperations.OpenFile($code)
        Start-Sleep 20
        Picture 'code'
        foreach ($pane in $dte.ToolWindows.OutputWindow.OutputWindowPanes) {
            if ($pane.Name -match 'Talos') { $area = $pane.TextDocument; Say "Output of $($pane.Name): $($area.StartPoint.CreateEditPoint().GetText($area.EndPoint))" }
        }
        Say "Usages above the definitions: $(@(All-Texts | Where-Object { $_ -match 'used by' }) -join ' | ')"
    } catch { Check 'A feature file opens' $false $_.Exception.Message }
}

# 6. Every window shows its content and not an error
$expected = [ordered]@{
    'Evidence' = 'Open evidence folder'; 'Screen inspector' = 'Refresh list'; 'Test recorder' = 'Refresh list'; 'Settings' = 'Open as JSON'
    'Run' = 'Start a case'; 'Cases' = 'SAMPLE-001'
}
foreach ($name in $expected.Keys) {
    if (!(Choose $name)) { Check "The window $name opens" $false 'no menu item'; continue }
    $texts = @(); $shown = @()
    for ($i = 0; $i -lt 6 -and !$shown; $i++) { Start-Sleep 5; $texts = All-Texts; $shown = @($texts | Where-Object { $_ -match [regex]::Escape($expected[$name]) }) }
    Picture "window-$($name -replace ' ', '-')"
    $error1 = @($texts | Where-Object { $_ -match 'exception was encountered|XamlParseException' }) | Select-Object -First 1
    Check "The window $name shows its content" ($shown.Count -gt 0 -and !$error1) $(if ($error1) { $error1.Substring(0, [Math]::Min(500, $error1.Length)) } else { "$($shown | Select-Object -First 1)" })
}
$dialog = Choose 'New TalosStep test project...'
Start-Sleep 10
Picture 'window-new-project'
$texts = All-Texts
Check 'The dialog of a new project shows its fields' ($dialog -and @($texts | Where-Object { $_ -match 'Title of the main window' }).Count -gt 0)
foreach ($window in Windows-Of $program.Id) { if ($window.Current.Name -match '^New TalosStep') { $close = Find-Named $window 'Close' ([System.Windows.Automation.ControlType]::Button); if ($close) { Press $close } } }
$inside = Find-Named $main 'Title of the main window' ([System.Windows.Automation.ControlType]::Edit)
if ($inside) { $close = @($main.FindAll($scope::Descendants, [System.Windows.Automation.PropertyCondition]::new($automation::NameProperty, 'New TalosStep test project'))) | ForEach-Object { Find-Named $_ 'Close' ([System.Windows.Automation.ControlType]::Button) } | Select-Object -First 1; if ($close) { Press $close } }
Start-Sleep 2

# 7. Run two cases of the list with a real application. The second one must fail and keep its evidence.
function Run-Case([string]$id, [string]$expected) {
    try {
        $null = Choose 'Cases'
        Start-Sleep 5
        $run = $null
        foreach ($window in Windows-Of $program.Id) {
            $label = @($window.FindAll($scope::Descendants, [System.Windows.Automation.Condition]::TrueCondition) | Where-Object { $_.Current.Name -match "^$id" }) | Select-Object -First 1
            # The button Run is in the same row as the case, so this goes up until a parent has one.
            for ($row = $label; $row -and !$run; $row = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($row)) {
                $run = Find-Named $row 'Run' ([System.Windows.Automation.ControlType]::Button)
            }
        }
        if (!$run) { Check "$id runs from the list: $expected" $false 'no button Run'; return }
        Press $run
        $result = $null
        $limit = [DateTime]::UtcNow.AddMinutes(4)
        while ([DateTime]::UtcNow -lt $limit -and !$result) {
            Start-Sleep 4
            foreach ($window in Windows-Of $program.Id) {
                $go = Find-Named $window 'Continue and do not show again' ([System.Windows.Automation.ControlType]::Button)
                if ($go) { Picture 'run-warning'; Press $go }
            }
            $result = @(All-Texts | Where-Object { $_ -match "^$id .*, (passed|failed|did not compile|no result|no test found|skipped|cancelled)" }) | Select-Object -First 1
        }
        Picture "run-$id"
        Check "$id runs from the list: $expected" ("$result" -match ", $expected") "$result"
        $null = Choose 'Run'
        Start-Sleep 5
        Picture "run-window-$id"
    } catch { Check "$id runs from the list: $expected" $false $_.Exception.Message; Picture 'run-error' }
}
Run-Case 'SAMPLE-001' 'passed'
Run-Case 'SAMPLE-003' 'failed'
try {
    foreach ($window in Windows-Of $program.Id) { $open = Find-Named $window 'Open evidence' ([System.Windows.Automation.ControlType]::Button); if ($open) { Press $open; break } }
    Start-Sleep 12
    Picture 'evidence'
    $texts = All-Texts
    Check 'The evidence of the failed case opens' (@($texts | Where-Object { $_ -eq 'Copy summary' }).Count -gt 0 -and @($texts | Where-Object { $_ -match 'This text does not exist' }).Count -gt 0)
} catch { Check 'The evidence of the failed case opens' $false $_.Exception.Message }

# 8. Create a project from the menu, as a new user does. It is the last one, because its cases have the same IDs.
function Fill([string]$label, [string]$value) {
    foreach ($window in Windows-Of $program.Id) {
        $box = Find-Named $window $label ([System.Windows.Automation.ControlType]::Edit)
        if ($box) { $box.SetFocus(); $box.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($value); return }
    }
    Say "No field: $label"
}
try {
    $null = Choose 'New TalosStep test project...'
    Start-Sleep 8
    Fill 'Project name' 'Second.UiTests'
    Fill 'Application (.exe)' "$trial\ShopProgram\Shop.exe"
    Fill 'Title of the main window' 'MainWindow'
    Fill 'Project name' 'Second.UiTests'
    Picture 'create-filled'
    foreach ($window in Windows-Of $program.Id) { $create = Find-Named $window 'Create' ([System.Windows.Automation.ControlType]::Button); if ($create) { Press $create; break } }
    $project = Join-Path $trial 'Second.UiTests\Second.UiTests.csproj'
    $limit = [DateTime]::UtcNow.AddMinutes(2)
    while ([DateTime]::UtcNow -lt $limit -and !((Test-Path $project) -and (Get-Content "$trial\Trial.sln" -Raw) -match 'Second.UiTests')) {
        Start-Sleep 4
        if ($dte) { try { $dte.ExecuteCommand('File.SaveAll') } catch { } }
    }
    Start-Sleep 5
    Picture 'created'
    Check 'The menu creates a project in the solution' ((Test-Path $project) -and (Get-Content "$trial\Trial.sln" -Raw) -match 'Second.UiTests')
    dotnet build $project | Out-Host
    Check 'The created project builds' ($LASTEXITCODE -eq 0)
} catch { Check 'The menu creates a project in the solution' $false $_.Exception.Message; Picture 'create-error' }
if ($dte) {
    try {
        foreach ($pane in $dte.ToolWindows.OutputWindow.OutputWindowPanes) {
            if ($pane.Name -like '*TalosStep*') { $document = $pane.TextDocument; $start = $document.StartPoint.CreateEditPoint(); Set-Content (Join-Path $Output 'output.txt') $start.GetText($document.EndPoint) }
        }
    } catch { Say "The output channel was not read: $($_.Exception.Message)" }
}

# 9. The template in the standard dialog, where most users look for it
function Find-Anywhere([string]$pattern, $type) {
    $condition = [System.Windows.Automation.PropertyCondition]::new($automation::ControlTypeProperty, $type)
    foreach ($window in Windows-Of $program.Id) {
        $found = @($window.FindAll($scope::Descendants, $condition)) | Where-Object { $_.Current.Name -match $pattern -and $_.Current.IsEnabled } | Select-Object -First 1
        if ($found) { return $found }
    }
}
try {
    $main.SetFocus()
    [System.Windows.Forms.SendKeys]::SendWait('^+n')
    Start-Sleep 15
    $search = Find-Anywhere 'Search for templates' ([System.Windows.Automation.ControlType]::Edit)
    if ($search) { $search.SetFocus() } else { Say 'No search box'; [System.Windows.Forms.SendKeys]::SendWait('%s') }
    Start-Sleep 1
    [System.Windows.Forms.SendKeys]::SendWait('TalosStep')
    Start-Sleep 12
    Picture 'template'
    $item = Find-Anywhere 'TalosStep UI Test Project' ([System.Windows.Automation.ControlType]::ListItem)
    Check 'Create a new project shows the TalosStep template' ($null -ne $item)
    if ($item) {
        $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        $started = Get-Date
        foreach ($page in 1..4) {
            Start-Sleep 5
            Picture "template-page-$page"
            $create = Find-Anywhere '^Create$' ([System.Windows.Automation.ControlType]::Button)
            if ($create) { Press $create; break }
            $next = Find-Anywhere '^Next$' ([System.Windows.Automation.ControlType]::Button)
            if ($next) { Press $next }
        }
        Start-Sleep 60
        Picture 'template-created'
        $made = Get-ChildItem "$env:USERPROFILE\source", $trial -Recurse -Filter talosstep.json -ErrorAction SilentlyContinue | Where-Object { $_.CreationTime -gt $started -and $_.FullName -notmatch '\\(bin|obj)\\' } | Select-Object -First 1
        Check 'The template of the standard dialog creates a project' ($null -ne $made) $made.FullName
        if ($made) {
            Get-ChildItem $made.DirectoryName | ForEach-Object { Say "  $($_.Name)" }
            Say (Get-Content $made.FullName -Raw)
            dotnet build $made.DirectoryName | Out-Host
            Check 'That project builds' ($LASTEXITCODE -eq 0)
        }
    }
} catch { Check 'Create a new project shows the TalosStep template' $false $_.Exception.Message; Picture 'template-error' }

# The log of the process of the extension
Get-ChildItem "$env:TEMP\VSLogs", "$env:LOCALAPPDATA\Temp\VSLogs" -File -ErrorAction SilentlyContinue | Sort-Object FullName -Unique | ForEach-Object {
    $file = $_.Name
    try {
        $stream = [IO.File]::Open($_.FullName, 'Open', 'Read', 'ReadWrite'); $text = [IO.StreamReader]::new($stream).ReadToEnd(); $stream.Close()
        [regex]::Matches($text, '[^<>]*(TalosStep|talosStep\.)[^<>]*(Exception|Error|ailed to)[^<>]*') | Select-Object -First 8 | ForEach-Object { Say "Log $file`: $(($_.Value -replace '\s+', ' ')[0..500] -join '')" }
    } catch { }
}

# 10. What Visual Studio wrote about the extension
if (Test-Path $activity) {
    try {
        ([xml](Get-Content $activity -Raw)).activity.entry | Where-Object { $_.type -eq 'Error' -or "$($_.description)" -match 'TalosStep' } | Select-Object -First 40 | ForEach-Object { Say "Activity $($_.type): $($_.source) $(("$($_.description)" -split '\r?\n' | Select-Object -First 4) -join ' / ')" }
    } catch { Say "The activity log was not read: $($_.Exception.Message)" }
}
if (!$program.HasExited) { $null = $program.CloseMainWindow(); if (!$program.WaitForExit(60000)) { Say 'Visual Studio did not close by itself.'; $program.Kill($true) } }
Start-Sleep 5
Check 'No helper process stays after Visual Studio closes' ((Helpers).Count -eq 0)
Say "$script:failed check(s) failed"
exit [Math]::Min($script:failed, 1)
