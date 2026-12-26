# What visual-studio.ps1 and store-pictures.ps1 share: how to find and press things in Visual Studio. They set $major, $Output and $program.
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
