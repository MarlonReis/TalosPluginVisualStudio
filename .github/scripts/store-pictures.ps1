# Records the extension in Visual Studio 2026 with a small example application, for the page of the store.
# store-pictures.ps1 -Package <file.vsix> -Output <folder>. It checks nothing: visual-studio.ps1 does that.
param([Parameter(Mandatory)][string]$Package, [Parameter(Mandatory)][string]$Output)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force $Output | Out-Null
$Output = (Resolve-Path $Output).Path
$Package = (Resolve-Path $Package).Path
$major = '18'
. $PSScriptRoot/visual-studio-tools.ps1
Add-Type -Namespace Native -Name Mouse -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint x, uint y, uint data, System.UIntPtr extra);
'@
$types = [System.Windows.Automation.ControlType]
$frames = Join-Path $Output 'frames'
New-Item -ItemType Directory -Force $frames | Out-Null

function Film([string]$name) { Set-Content "$frames/film" $name; Say "Film: $name"; Start-Sleep -Milliseconds 700 }
function Cut { Start-Sleep 1; Set-Content "$frames/film" ''; Start-Sleep -Milliseconds 500 }
function Slide([double]$x, [double]$y) {
    $from = [System.Windows.Forms.Cursor]::Position
    foreach ($i in 1..8) { $null = [Native.Mouse]::SetCursorPos([int]($from.X + ($x - $from.X) * $i / 8), [int]($from.Y + ($y - $from.Y) * $i / 8)); Start-Sleep -Milliseconds 60 }
}
function Click([double]$x, [double]$y) { Slide $x $y; Start-Sleep -Milliseconds 300; [Native.Mouse]::mouse_event(2, 0, 0, 0, 0); [Native.Mouse]::mouse_event(4, 0, 0, 0, 0) }
function Drag([int]$x, [int]$y, [int]$toX, [int]$toY) {
    Slide $x $y; Start-Sleep -Milliseconds 400; [Native.Mouse]::mouse_event(2, 0, 0, 0, 0); Start-Sleep -Milliseconds 300
    Slide $toX $toY; Start-Sleep -Milliseconds 300; [Native.Mouse]::mouse_event(4, 0, 0, 0, 0); Start-Sleep 2
}
function Studio([scriptblock]$work) {
    # Visual Studio refuses a call while it is busy
    for ($try = 1; $true; $try++) { try { return & $work } catch { if ($try -ge 10) { throw }; Start-Sleep 2 } }
}
function Open-File([string]$path, [int]$wait = 8) { $null = Studio { $dte.ItemOperations.OpenFile($path) }; Start-Sleep $wait }
function Text-File([string]$path, [string]$text) { [IO.File]::WriteAllText($path, ($text -replace "`r?`n", "`r`n") + "`r`n") }
function Click-On($element) {
    if (!$element) { return $false }
    $place = $element.Current.BoundingRectangle
    if ($place.IsEmpty) { return $false }
    Click ($place.X + $place.Width / 2) ($place.Y + $place.Height / 2); $true
}
function Any([string]$pattern, $type) {
    foreach ($window in Windows-Of $program.Id) {
        $all = @($window.FindAll($scope::Descendants, [System.Windows.Automation.PropertyCondition]::new($automation::ControlTypeProperty, $type)))
        $found = $all | Where-Object { $_.Current.Name -match $pattern -and !$_.Current.IsOffscreen -and !$_.Current.BoundingRectangle.IsEmpty } | Select-Object -First 1
        if ($found) { return $found }
    }
}
function Wait-For([string]$pattern, [int]$seconds = 60) {
    $limit = [DateTime]::UtcNow.AddSeconds($seconds)
    while ([DateTime]::UtcNow -lt $limit) { $text = @(All-Texts | Where-Object { $_ -match $pattern }) | Select-Object -First 1; if ($text) { return $text }; Start-Sleep -Milliseconds 700 }
    Say "Not seen: $pattern"
}
function Write-Keys([string]$text) { foreach ($letter in $text.ToCharArray()) { [System.Windows.Forms.SendKeys]::SendWait(("$letter" -replace '([+^%~(){}\[\]])', '{$1}')); Start-Sleep -Milliseconds 70 } }
function Keys([string]$keys, [int]$wait = 600) { [System.Windows.Forms.SendKeys]::SendWait($keys); Start-Sleep -Milliseconds $wait }
function Part([string]$name, [scriptblock]$work) {
    try { & $work } catch { Say "Part $name stopped: $($_.Exception.Message) $($_.InvocationInfo.PositionMessage)" }
    Cut; Picture "end-$name"
}
function Close-All {
    Keys '^+s' 2500
    foreach ($window in Windows-Of $program.Id) {
        # Each pane has its own close button, next to its title
        for ($i = 0; $i -lt 8; $i++) {
            $close = @($window.FindAll($scope::Descendants, [System.Windows.Automation.PropertyCondition]::new($automation::AutomationIdProperty, 'HideButton'))) | Where-Object { !$_.Current.IsOffscreen } | Select-Object -First 1
            if (!$close) { break }
            try { Press $close } catch { break }
            Start-Sleep 1
        }
    }
    try { $dte.ExecuteCommand('File.SaveAll') } catch { }
    try { $dte.ExecuteCommand('Window.CloseAllDocuments') } catch { }
    Start-Sleep 2
}

$studio = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -version '[18.0,19.0)' -format json | ConvertFrom-Json | Select-Object -First 1
try { Set-DisplayResolution -Width 1600 -Height 900 -Force; Start-Sleep 3 } catch { Say "Screen: $($_.Exception.Message)" }
$install = Start-Process (Join-Path $studio.installationPath 'Common7\IDE\VSIXInstaller.exe') -ArgumentList '/quiet', "/instanceIds:$($studio.instanceId)", "`"$Package`"" -PassThru
$null = $install.WaitForExit(600000)
Say "Installed: $($install.ExitCode)"

# The example: a small window for orders, and three cases
$home1 = 'C:\Samples\Orders'
New-Item -ItemType Directory -Force $home1 | Out-Null
Push-Location $home1
dotnet new install TalosStep.Templates@0.2.0 | Out-Host
dotnet new talosstep-uitest -n Orders.UiTests -o Orders.UiTests --application "$home1\App\Orders.exe" --windowTitle Orders | Out-Host
dotnet new wpf -n Orders -o Orders | Out-Host
Set-Content Orders\MainWindow.xaml @'
<Window x:Class="Orders.MainWindow" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Title="Orders" Width="470" Height="430" Left="1090" Top="150" WindowStartupLocation="Manual" FontFamily="Segoe UI" FontSize="15" Background="#F6F4FB">
    <DockPanel>
        <Border DockPanel.Dock="Top" Background="#5C2D91" Padding="20,14"><TextBlock Text="New order" Foreground="White" FontSize="22" FontWeight="SemiBold" /></Border>
        <StackPanel Margin="20,14">
            <TextBlock Text="Customer" Foreground="#555" />
            <TextBox x:Name="Customer" Margin="0,4,0,12" Padding="6" />
            <TextBlock Text="Quantity" Foreground="#555" />
            <TextBox x:Name="Quantity" Margin="0,4,0,12" Padding="6" TextChanged="Count" />
            <TextBlock x:Name="Total" Text="Total: 0.00" FontSize="20" FontWeight="SemiBold" Foreground="#5C2D91" Margin="0,2,0,14" />
            <Button x:Name="Save" Content="Save order" Padding="16,8" HorizontalAlignment="Left" Background="#5C2D91" Foreground="White" BorderThickness="0" Click="Keep" />
            <TextBlock x:Name="Message" Margin="0,12,0,0" Foreground="#107C10" FontSize="17" FontWeight="SemiBold" />
        </StackPanel>
    </DockPanel>
</Window>
'@
Set-Content Orders\MainWindow.xaml.cs @'
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Orders;

public partial class MainWindow : Window
{
    // The file simulates a version of the application with a mistake, so that the same test passes and later fails.
    private static readonly bool Mistake = File.Exists(@"C:\Samples\Orders\mistake.txt");

    public MainWindow() => InitializeComponent();

    private void Count(object sender, TextChangedEventArgs e)
    {
        _ = int.TryParse(Quantity.Text, out var count);
        var total = count * 10m;
        if (count >= 10 && !Mistake) total *= 0.9m;
        Total.Text = "Total: " + total.ToString("0.00", CultureInfo.InvariantCulture);
    }

    private void Keep(object sender, RoutedEventArgs e) => Message.Text = Customer.Text.Length > 0 ? "Order saved" : "Write the customer";
}
'@
dotnet build Orders -c Release -o App | Out-Host
$feature = "$home1\Orders.UiTests\Features\Orders.feature"
Get-ChildItem Orders.UiTests\Features -Filter *.feature | Remove-Item
Text-File $feature @'
Feature: Orders

  @Smoke @ORDER-001
  Scenario: Save an order
    Given the application is open
    When I fill "#Customer" with "Ana"
    And I fill "#Quantity" with "3"
    And I click "#Save"
    Then I see "Order saved"

  @ORDER-002
  Scenario: Ten products have a discount
    Given the application is open
    When I fill "#Customer" with "Ana"
    And I fill "#Quantity" with "10"
    Then I see "Total: 90.00"

  @ORDER-003
  Scenario: An order needs a customer
    Given the application is open
    When I click "#Save"
    Then I see "Write the customer"
'@
Say (Get-Content Orders.UiTests\talosstep.json -Raw)
dotnet new sln -n Orders --format sln | Out-Host
dotnet sln Orders.sln add Orders.UiTests | Out-Host
dotnet build Orders.sln | Out-Host
dotnet new uninstall TalosStep.Templates | Out-Host
Pop-Location

# The options are written before Visual Studio opens
$options = @{ 'talosStep.trustedFolders' = $home1; 'talosStep.warnBeforeRun' = $false; 'talosStep.keepPassingVideo' = $true } | ConvertTo-Json
Get-ChildItem "$env:LOCALAPPDATA\Microsoft\VisualStudio" -Directory -Filter '18.0_*' | ForEach-Object {
    $file = Join-Path $_.FullName 'settings.json'
    Say "Options: $file, there before: $(Test-Path $file) $(if (Test-Path $file) { Get-Content $file -Raw })"
    Set-Content $file $options
}

$program = Start-Process (Join-Path $studio.installationPath 'Common7\IDE\devenv.exe') -ArgumentList "`"$home1\Orders.sln`"", '/NoSplash' -PassThru
$skip = 'Skip this for now.', 'Skip this for now', 'Not now, maybe later.', 'Skip and add accounts later.', 'Start Visual Studio', 'Trust and Continue', 'Continue without signing in'
$limit = [DateTime]::UtcNow.AddMinutes(8); $menu = $null
while ([DateTime]::UtcNow -lt $limit -and !$menu) {
    Start-Sleep 5
    try { Close-Extras; foreach ($window in Windows-Of $program.Id) { if (!$menu) { $menu = Find-Named $window 'TalosStep' $types::MenuItem } } } catch { Say "While opening: $($_.Exception.Message)" }
}
Start-Sleep 10
$dte = Get-Dte
Say "Solution: $($dte.Solution.FullName)"
$recorder = Start-Process pwsh -ArgumentList '-NoProfile', '-File', "`"$PSScriptRoot/store-recorder.ps1`"", '-Folder', "`"$frames`"" -WindowStyle Hidden -PassThru
if (Choose 'About TalosStep') { $null = Wait-For 'Helper process: '; Keys '{ESC}' 2000 }

Part 'warm' {
    $null = Choose 'Cases'; $null = Wait-For 'ORDER-001'; Picture 'cases-first'
    foreach ($window in Windows-Of $program.Id) { $window.FindAll($scope::Descendants, [System.Windows.Automation.PropertyCondition]::new($automation::ControlTypeProperty, $types::Button)) | ForEach-Object { "$($_.Current.AutomationId)|$($_.Current.Name)|$($_.Current.BoundingRectangle)" } | Select-Object -Unique | ForEach-Object { Say "Button $_" } }
    Say ((All-Texts | Where-Object { $_ -match 'could not be' }) -join ' | ')
    Get-ChildItem "$env:LOCALAPPDATA\Microsoft\VisualStudio" -Recurse -Filter 'settings.json' -ErrorAction SilentlyContinue | ForEach-Object { Say "Options now: $($_.FullName) $(Get-Content $_.FullName -Raw)" }
}

# Run a case from the text above the scenario, while the steps appear below
Part 'run' {
    Close-All
    Open-File $feature 12
    $null = Choose 'Run'; Start-Sleep 5; Drag 500 619 500 540; Picture 'run-start'
    Slide 700 480
    Film 'run'
    $lens = Windows-Of $program.Id | ForEach-Object { $_.FindAll($scope::Descendants, [System.Windows.Automation.PropertyCondition]::new($automation::NameProperty, 'Run')) } |
        Where-Object { $_.Current.ControlType -eq $types::Text -and !$_.Current.IsOffscreen -and $_.Current.BoundingRectangle.X -lt 200 } |
        Sort-Object { $_.Current.BoundingRectangle.Y } | Select-Object -First 1
    Say "Lens: $($lens.Current.ControlType.ProgrammaticName) $($lens.Current.BoundingRectangle)"
    if (!(Click-On $lens)) { Click 132 172 }
    # Reading the whole window while Visual Studio works can stop for ever
    Start-Sleep 28
}

# All cases of the list
Part 'cases' {
    Close-All
    Open-File $feature
    $null = Choose 'Cases'; $null = Wait-For 'ORDER-001'; Start-Sleep 2
    Drag 203 400 640 400; Picture 'cases-start'
    Film 'cases'
    $null = Click-On (Any '^Run all$' $types::Button)
    $null = Wait-For '3 passed' 180
    Start-Sleep 3
}

# The application has a mistake now. The case that passed fails, and the evidence says why.
Part 'investigate' {
    Set-Content "$home1\mistake.txt" 'yes'
    $null = Choose 'Run'; Start-Sleep 4; Picture 'investigate-start'
    Film 'investigate'
    $row = Any '^ORDER-002' $types::ListItem
    $null = Click-On (Find-Named $row 'Run' $types::Button)
    $null = Wait-For '^(failed|timed out)$' 120
    Start-Sleep 2
    $null = Click-On (Any '^Open evidence$' $types::Button)
    $null = Wait-For '^Copy summary$'
    Start-Sleep 6
    Cut
    foreach ($name in 'Cases', 'Run') { $null = Choose $name; Start-Sleep 2; try { $dte.ExecuteCommand('Window.CloseToolWindow') } catch { Say "Close $name`: $($_.Exception.Message)" } }
    Start-Sleep 3
    Film 'evidence'
    Start-Sleep 5
}
Remove-Item "$home1\mistake.txt" -ErrorAction SilentlyContinue

# Find the selector of a button with a click
Part 'inspect' {
    Close-All
    $app = Start-Process "$home1\App\Orders.exe" -PassThru
    Start-Sleep 4
    $automation::FromHandle($app.MainWindowHandle).GetCurrentPattern([System.Windows.Automation.TransformPattern]::Pattern).Move(60, 200)
    Open-File $feature
    $null = Choose 'Screen inspector'; $null = Wait-For 'Refresh list'; Picture 'inspect-open'
    Drag 1391 400 600 400
    Press (Any '^Read controls$' $types::Button); Start-Sleep 5
    Picture 'inspect-start'
    Film 'inspect'
    $null = Click-On (Any '^Pick on screen$' $types::Button)
    Start-Sleep 2
    $button = Find-Named ($automation::FromHandle($app.MainWindowHandle)) 'Save order' $types::Button
    $place = $button.Current.BoundingRectangle
    Say "Button of the application: $place"
    Slide ($place.X + 30) ($place.Y + 15); Start-Sleep 2
    Click ($place.X + 40) ($place.Y + 15)
    Start-Sleep 5
    $null = Click-On (Any '^Use$' $types::Button); Start-Sleep 2
    $null = Click-On (Any '^Test selector$' $types::Button); Start-Sleep 4
    Cut
    Stop-Process $app
}

# Write a scenario with suggestions, and create a step that does not exist
Part 'write' {
    Close-All
    Open-File $feature
    $selection = $dte.ActiveDocument.Selection
    $selection.EndOfDocument($false)
    Film 'write'
    Write-Keys '  @ORDER-004'; Keys '{ENTER}' 300
    Keys '{HOME}+{END}{DEL}' 200
    Write-Keys '  Scenario: Cancel an order'; Keys '{ENTER}' 400
    Keys '{HOME}+{END}{DEL}' 200
    Write-Keys '    Given the'; Start-Sleep 2; Keys '^ ' 2500; Picture 'write-list'; Keys '{TAB}' 1200
    Picture 'write-accepted'
    Keys '{END}{ENTER}' 300; Keys '{HOME}+{END}{DEL}' 200
    Write-Keys '    When I cancel the order'; Start-Sleep 5; Picture 'write-missing'
    Keys '^.' 4000; Picture 'write-bulb'
    Keys '{ENTER}' 6000
    Picture 'write-generated'
    Say "Active: $($dte.ActiveDocument.FullName)"
    Open-File "$home1\Orders.UiTests\StepDefinitions.cs" 12
    Cut; Picture 'code'
}

# A new project
Part 'create' {
    Close-All
    $null = Choose 'New TalosStep test project...'; $null = Wait-For 'Title of the main window'; Start-Sleep 2
    Film 'create'
    foreach ($field in ('Project name', 'Orders.Smoke'), ('Application (.exe)', "$home1\App\Orders.exe"), ('Title of the main window', 'Orders')) {
        $null = Click-On (Any "^$([regex]::Escape($field[0]))$" $types::Edit); Keys '^a' 200; Write-Keys $field[1]; Start-Sleep -Milliseconds 500
    }
    $null = Click-On (Any '^Create$' $types::Button)
    Start-Sleep 10
    Picture 'create-done'
    $null = Choose 'Cases'; Start-Sleep 6
}
Part 'template' {
    Keys '{ESC}' 500
    $null = Studio { $dte.ExecuteCommand('File.NewProject') }; Start-Sleep 15
    Film 'template'
    $search = Any 'Search for templates' $types::Edit
    if ($search) { $search.SetFocus() }
    Write-Keys 'TalosStep'; Start-Sleep 8
}
Set-Content "$frames/stop" 'yes'
Start-Sleep 2
Remove-Item "$frames/film", "$frames/stop"
Say "$((Get-ChildItem $frames).Count) pictures"
$program.Kill($true)
exit 0
