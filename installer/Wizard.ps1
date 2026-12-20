#requires -Version 5.1
# Offline WPF front end. Every review and execution goes through Install.ps1.
[CmdletBinding()]
param([switch] $Preview)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
. "$PSScriptRoot\BrowserGuide.ps1"
[xml]$layout = [IO.File]::ReadAllText("$PSScriptRoot\Wizard.xaml")
$window = [Windows.Markup.XamlReader]::Load([Xml.XmlNodeReader]::new($layout))
$ui = @{}
foreach ($n in $layout.SelectNodes('//*[@Name]')) {
    $id = $n.GetAttribute('Name')
    $ui[$id] = $window.FindName($id)
}
$window.MaxHeight = [Windows.SystemParameters]::WorkArea.Height
$window.MaxWidth = [Windows.SystemParameters]::WorkArea.Width
$pages = 'Welcome','Check','Choose','Review','Run','Extensions','Finish'
$labels = 'Welcome','This PC','Features','Review','Install','Extensions','Finish'
$titles = 'Make your desktop yours','Check this PC','Choose your features','Review your choices','Setting up Glaze','Set up browser extensions','Your desktop is ready'
$intro = @(
    'Switch windows, launch apps and find files from one search box.',
    'Setup checks your computer and the offline package before making changes.',
    'GlazeWM and the launcher are included. Select or focus an option to see an example.',
    'Review what will change. Go back to adjust your selections.',
    'Keep this window open. Check for Windows approval prompts during installation.',
    'Glaze is installed. Complete the manual steps for the browsers you selected.',
    'Try Alt+Space, type an app name and press Ctrl+1 to open the first result.'
)
$buttons = '_Check this PC','_Continue','_Review','_Install','','_Finish','_Done'
$state = @{finish=$null;awaitingStartup=$false;visited=@{}; hasGuides=$false; revisit=$false; trust=$null; result=$null; page=0; busy=$false; plan=$null; base=$null; feature='zebar'; prev=$null; loading=$false; worker=$null; failed=$false}
$boxes = [ordered]@{}
$names = [ordered]@{
    zebar='Zebar status bar';index='Index files on this drive';clipboard='Clipboard history'
    browserTabs='Local browser tab search';Chrome='Chrome extension';Edge='Edge extension'
}
function Set-Visible($Control, [bool]$Visible) {
    $Control.Visibility = if ($Visible) { 'Visible' } else { 'Collapsed' }
}
function Test-CanConfigure {
    $p=$state.base
    return $p -and $p.status -ne 'blocked' -and (!$p.unmanaged -or $ui.Adopt.IsChecked) -and (!$p.existingConfig -or $ui.Replace.IsChecked)
}
function Update-Stages {
    $index=$state.page
    $ui.StageHint.Visibility='Hidden'
    for($i=0;$i -lt $pages.Count;$i++){
        $line=$ui.Steps.Children[$i]
        $line.IsEnabled= !$state.busy -and $state.visited.ContainsKey($i) -and $i -ne $index -and (
            ($index -lt 4 -and $i -lt 4 -and ($i -lt 2 -or ((Test-CanConfigure) -and
                ($i -ne 2 -or ($ui.Configure.IsChecked -and $state.base.full))))) -or
            ($index -ge 5 -and $i -eq 5 -and $state.hasGuides))
        if($line.IsEnabled){$ui.StageHint.Visibility='Visible'}
        $line.Foreground=if($i -eq $index){'#8AF4DD'}elseif($line.IsEnabled){'#F2FAFF'}else{'#AFC3DA'}
        $line.FontWeight=if($i -eq $index){'Bold'}else{'Normal'}
        $line.Content=('{0:00}    {1}' -f ($i+1),$labels[$i])
    }
}
function Show-Page([int]$Index) {
    $state.page=$Index
    $state.visited[$Index]=$true
    for($i=0;$i -lt $pages.Count;$i++) {
        Set-Visible $ui[$pages[$i]] ($i -eq $Index)
    }
    Update-Stages
    $ui.Kicker.Text="STEP $($Index+1) OF $($pages.Count)"
    $ui.Heading.Text=$titles[$Index]
    $ui.Lead.Text=$intro[$Index]
    $ui.Next.Content=$buttons[$Index]
    $ui.Next.IsEnabled=$true
    Set-Visible $ui.Next ($Index -ne 4)
    Set-Visible $ui.Back ($Index -in 1,2,3 -or ($Index -eq 6 -and $state.hasGuides))
    Set-Visible $ui.Cancel ($Index -lt 4)
    Set-Visible $ui.LogPanel ($Index -ge 3 -and $Index -ne 5)
    if ($Index -eq 5 -and $state.revisit) {
        Set-Visible $ui.Back $true
        $ui.Next.Content='_Done'
    }
    $ui.Scroller.ScrollToTop()
    $ui.BusyText.Text=''
    if ($Index -eq 1) { Update-Check }
    if ($Index -eq 2) { Update-Example }
}
function Update-Check {
    $b=$state.base
    if (!$b) { return }
    Update-Stages
    $ui.Next.IsEnabled= !$state.busy -and (Test-CanConfigure)
    if ($b.status -eq 'blocked') { $ui.Next.Content='_Retry'; $ui.Next.IsEnabled=!$state.busy }
}
function Update-Example {
    if ($state.loading) { return }
    $key=$state.feature
    $box=$boxes[$key]
    $on=$box.IsChecked
    $ui.ExampleTitle.Text=$names[$key]
    $bar=$boxes.zebar.IsChecked
    Set-Visible $ui.BarControls $bar
    Set-Visible $ui.BarSample ($key -eq 'zebar' -and $on)
    Set-Visible $ui.Graph ($ui.StyleBox.SelectedIndex -eq 0)
    $ui.BarSample.Height=34+$ui.HeightBox.SelectedIndex
    $sample,$text=switch ($key) {
        'zebar' {
            if($on){
                $style=if($ui.StyleBox.SelectedIndex -eq 1){'Compact'}else{'Graph'}
                "$style   /   $($ui.HeightBox.SelectedItem)"
                'See workspaces, system activity and a clock. Right-click a workspace to pick a window.'
            }else{'11  |  Full desktop'; 'Keep more space for windows. Workspace shortcuts still work.'}
        }
        'index' {
            if($on){'tax 24|> Tax return 2024.pdf'; 'Build a local file index in the background. Search with part of a filename. Add other drives in launcher settings.'}
            else{'paint|> Paint   Application'; 'Keep app and window search. GlazeIndex can stay installed without starting automatically.'}
        }
        'clipboard' {
            if($on){'"address|> 12 Garden Lane'; 'Find and paste earlier copies. History can retain text, images and copied files locally across restarts. Review limits or clear it in Settings.'}
            else{'Ctrl+C   >   Ctrl+V'; 'Use Windows copy and paste. Turning off launcher history can erase previously saved items.'}
        }
        'browserTabs' {
            if($on){'notes|> Notes       App|  Notes       Window|  Notes       Tab'; 'Include local browser tab results. The extensions below add direct switching to individual tabs.'}
            else{'notes|> Notes       App|  Notes       Window'; 'Skip local tab discovery. Browser extension access is a separate choice.'}
        }
        {$_ -in 'Chrome','Edge'} {
            if($on){
                "^budget|> Budget   $key tab"
                $how=if($box.Tag -in $state.manual){"$key requires manual setup on this PC. Follow the guide in Extensions after installation."}else{'Setup requests automatic installation by policy. Restart the browser and verify the extension.'}
                "Switch directly to tabs. The extension reads tab details and captures previews. $how"
            }
            else{"$key|> Open browser"; 'Use the regular browser window. The local tab search switch works separately.'}
        }
    }
    if(!$box.IsEnabled){$text=[string]$box.ToolTip}
    $ui.Example.Text=$sample.Replace('|',[Environment]::NewLine)
    $ui.Explanation.Text=$text
}
function Collect-Choices {
    $result=[ordered]@{}
    foreach($key in $boxes.Keys){ if ($key -notin 'Chrome','Edge') { $result[$key]=[bool]$boxes[$key].IsChecked } }
    $result.browserExtension=@('Chrome','Edge' | Where-Object {$boxes[$_].IsChecked})
    $result.barStyle=if($ui.StyleBox.SelectedIndex -eq 1){'compact'}else{'graph'}
    $result.barHeight=34+$ui.HeightBox.SelectedIndex
    return [pscustomobject]$result
}
function Set-Choices($Options) {
    $state.loading=$true
    foreach ($key in $boxes.Keys) {
        $boxes[$key].IsChecked=if($key -in 'Chrome','Edge'){$key -in $Options.browserExtension}else{[bool]$Options.$key}
    }
    $ui.StyleBox.SelectedIndex=if($Options.barStyle -eq 'compact'){1}else{0}
    $ui.HeightBox.SelectedIndex=[int]$Options.barHeight-34
    $state.loading=$false
    Update-Example
}
function Apply-Preset([string]$Preset) {
    $old=Collect-Choices
    if ($Preset -eq 'Undo') { Set-Choices $state.prev }
    else {
        foreach ($key in $boxes.Keys) {
            if ($boxes[$key].IsEnabled) {
                $boxes[$key].IsChecked=($Preset -eq 'All' -or ($Preset -eq 'Recommended' -and $key -in 'zebar','browserTabs'))
            }
        }
        if($Preset -eq 'Recommended' -and $ui.BarControls.IsEnabled){Use-BarRecommendation}
    }
    $state.prev=$old
    $ui.Undo.IsEnabled=$true
    Update-Example
}
function Get-BarRecommendation([int]$Width, [int]$Height) {
    # WPF reports the usable resolution after Windows display scaling.
    $small=$Width -le 1280 -or $Height -le 800
    $style=if($small){'Compact'}else{'Graph'}
    $size=if($small){34}elseif($Width -ge 2560 -and $Height -ge 1440){42}else{38}
    [pscustomobject]@{Style=$style; Height=$size; Screen="$Width x $Height"}
}
function Use-BarRecommendation {
    $ui.StyleBox.SelectedIndex=if($state.bar.Style -eq 'Compact'){1}else{0}
    $ui.HeightBox.SelectedIndex=$state.bar.Height-34
}
function Add-CheckRow([string]$Kind,[string]$Message,[string]$Detail='') {
    if(!$Detail){
        $Detail=switch($Kind){
            'admin' {'This program is missing or out of date. Approve the Windows administrator prompt to install it from the offline package.'}
            'info' {'This browser is optional. Install it separately and rerun setup if you want its extension.'}
            'manual' {'Automatic installation is unavailable on this PC. Choose the extension in Features, then follow its guide after installation.'}
            'blocked' {'Setup cannot complete this item. '+$Message}
            default {'This check passed. No action is needed.'}
        }
    }
    $symbol,$color=switch($Kind) {
        'ok'      {0xE73E; '#08744A'}
        'blocked' {0xEA39; '#B42334'}
        default   {0xE7BA; '#A45A00'}
    }
    $row=[Windows.Controls.DockPanel]::new()
    $row.Margin='0,3,0,3'
    $row.Background='Transparent'
    $row.ToolTip=$Detail
    $row.SetValue([Windows.Automation.AutomationProperties]::HelpTextProperty,$Detail)
    [Windows.Controls.ToolTipService]::SetInitialShowDelay($row,200)
    $icon=[Windows.Controls.TextBlock]::new()
    $icon.Text=[char]$symbol
    $icon.ToolTip=$Detail
    $icon.FontFamily='Segoe MDL2 Assets'
    $icon.Foreground=$color
    $icon.Width=28
    $icon.Margin='0,3,0,0'
    $label=[Windows.Controls.TextBlock]::new()
    $label.Text=$Message
    $label.TextWrapping='Wrap'
    $null=$row.Children.Add($icon)
    $null=$row.Children.Add($label)
    $null=$ui.Machine.Children.Add($row)
}
function Show-Detection($Plan) {
    $state.visited=@{0=$true}
    $state.hasGuides=$false
    $state.revisit=$false
    $state.base=$Plan
    $state.manual=@()
    $ui.Build.Text="Windows x64    $($Plan.version)"
    $ui.Machine.Children.Clear()
    if ($Plan.mediaVerified) { Add-CheckRow ok "Offline package verified   /   $($Plan.version)" }
    if ($Plan.current) {
        if ($Plan.operation -eq 'update') { Add-CheckRow ok 'Managed desktop detected' }
        elseif ($Plan.existingConfig -or $Plan.unmanaged) { Add-CheckRow manual 'Existing desktop files need your approval' 'Review the adoption and backup options below. Setup will not replace existing files without permission.' }
        else { Add-CheckRow ok 'New installation for this Windows account' }
        $space="$($Plan.availableMB) MB free on the profile drive   /   $($Plan.payloadMB) MB in package"
        if($Plan.availableMB -lt $Plan.payloadMB){Add-CheckRow blocked $space 'Free space on the profile drive, then retry the check.'}
        else{Add-CheckRow ok $space}
    }
    foreach ($p in $Plan.prerequisites) {
        $item="$($p.name)  $($p.version)"
        if ($p.installed) { Add-CheckRow ok "$item    Already installed" }
        else { Add-CheckRow admin "$item    Requires administrator approval" }
    }
    foreach ($b in $Plan.browsers) {
        $item=$b.Browser
        if (!$b.Installed) { Add-CheckRow info "$item    Not installed" }
        elseif ($b.Mode -eq 'blocked') { Add-CheckRow blocked "$item    Blocked. $($b.Reasons -join ', ')" "Browser policy prevents installation. $($b.Reasons -join ' ') Ask your administrator for help." }
        elseif ($b.Mode -eq 'force') { Add-CheckRow ok "$item    Automatic extension setup via policy. Verify after restart." }
        else { Add-CheckRow manual "$item    Manual extension setup. A guide follows installation." }
    }
    if ($Plan.status -eq 'blocked') { Add-CheckRow blocked 'Setup cannot continue. See details below.' $Plan.reason }
    $ui.Notice.Text=@($Plan.reason,$Plan.recovery) -join ' '
    Set-Visible $ui.Maintenance ($Plan.operation -eq 'update' -and $Plan.full)
    Set-Visible $ui.Replace $Plan.existingConfig
    Set-Visible $ui.Adopt $Plan.unmanaged
    Set-Visible $ui.InstalledGuides $false
    if($Plan.operation -eq 'update' -and $Plan.full -and $Plan.status -ne 'blocked'){
        Set-ResultGuides $Plan -Installed
        Set-Visible $ui.InstalledGuides $state.hasGuides
    }
    $ui.Adopt.IsChecked=$false
    $ui.Replace.IsChecked=$false
    $ui.Configure.IsChecked=$true
    if ($Plan.current) {
        $ui.Undo.IsEnabled=$false
        $disabled=@()
        foreach($key in 'Chrome','Edge'){
            $box=$boxes[$key]
            $why=''
            $b=$Plan.browsers | Where-Object Browser -eq $key
            if(!$b -or !$b.Installed){$why="$key is not installed."}
            elseif($b.Mode -eq 'blocked'){$why="$key is blocked. $($b.Reasons -join ' ')"}
            if(!$why -and $b.Mode -eq 'unpacked'){$state.manual+=$key}
            $box.Content=if(!$why -and $b.Mode -eq 'force'){"$key extension (automatic)"}else{$names[$key]}
            $box.IsEnabled=!$why
            $box.ToolTip=$why
            if($why){$disabled+=$why}
        }
        $ui.ManualNote.Text=if($state.manual.Count -eq 1){
            "$($state.manual[0]) requires manual extension setup on this PC. Follow the guide after installation."
        }elseif($state.manual.Count -gt 1){
            'Chrome and Edge require manual extension setup on this PC. Follow the guides after installation.'
        }else{''}
        Set-Visible $ui.ManualNote ([bool]$state.manual.Count)
        $ui.BarControls.IsEnabled=!$Plan.barPreferences
        $state.bar=Get-BarRecommendation ([Windows.SystemParameters]::PrimaryScreenWidth) ([Windows.SystemParameters]::PrimaryScreenHeight)
        $ui.BarAdvice.Text=if($Plan.barPreferences){'Keeping your current bar. Change it in Zebar settings.'}else{
            "Recommended for your $($state.bar.Screen) screen at current scaling: $($state.bar.Style), $($state.bar.Height) px. Change it here or later in Zebar settings."
        }
        $ui.Unavailable.Text=$disabled -join ' '
        Set-Visible $ui.Unavailable ([bool]$disabled.Count)
        Set-Choices $Plan.current
        if($Plan.operation -eq 'install' -and !$Plan.barPreferences){Use-BarRecommendation}
    }
    Show-Page 1
}
function Update-Review {
    $p=$state.plan
    if (!$p) {return}
    $ui.Next.IsEnabled= !$state.busy -and !$Preview -and ($p.status -eq 'ready' -or ($p.status -eq 'needs-input' -and $p.clipboardWarning -and !$p.issues.Count)) -and
        (!$p.clipboardWarning -or $ui.Loss.IsChecked) -and ($p.operation -ne 'remove' -or $ui.ConfirmRemove.IsChecked)
}
function Show-Review($p) {
    $state.plan=$p
    Show-Page 3
    $ui.Next.Content = switch($p.operation){'remove'{'_Uninstall'} 'install'{'_Install'} default{'_Apply changes'}}
    $ui.Summary.Text=@(
        if($p.operation -eq 'remove'){
            "Remove   /   $($p.actions -join ', ')"
            'Keep preferences, clipboard history and the file index. The GlazeWM config moves to a backup. GlazeWM and Zebar programs stay installed.'
        }elseif ($p.proposed) {
            if($p.full){
                'Save your work and close other windows before installing.'
                'GlazeWM  +  GlazeLauncher  /  Choose startup options at the end.'
            }
            else{"Component update   /   $($p.actions -join ', ')"}
            foreach($key in $names.Keys) {
                if($key -in 'Chrome','Edge'){$was=$key -in $p.current.browserExtension; $now=$key -in $p.proposed.browserExtension}
                else{$was=$p.current.$key; $now=$p.proposed.$key}
                $value=if($now){'On'}else{'Off'}
                if($was -ne $now){$value=$(if($was){'On'}else{'Off'})+'  ->  '+$value}
                if($key -eq 'zebar' -and $now){$value+="   $($p.proposed.barStyle), $($p.proposed.barHeight) px"}
                "$($names[$key])     $value"
            }
            if($p.proposed.clipboard){'Clipboard content is stored locally and can include sensitive data.'}
            if($p.proposed.index){'Background file indexing uses local storage on this PC.'}
            if ($p.existingConfig){'Backup and replace the existing GlazeWM config.'}
            if ($p.unmanaged){'Adopt the existing program folders. Setup will manage their updates and removal.'}
            if ($p.gap){$p.gap}
            if ($p.operation -ne 'install'){'Setup saves replaced files alongside their originals with a .before-install suffix.'}
            foreach ($b in $p.browsers | Where-Object Selected){
                if ($b.Mode -eq 'unpacked'){"$($b.Browser) requires Developer mode and Load unpacked."}
                elseif($b.Mode -eq 'force'){"Verify the $($b.Browser) deployment policy after restarting."}
            }
            $need=@($p.prerequisites | Where-Object {!$_.installed} | ForEach-Object name)
            if($need.Count) {"Windows may require a restart. Approvals for $($need -join ', ')."}
        }
    ) -join [Environment]::NewLine
    $ui.Risk.Text=if($Preview){'Preview only. Installation is disabled.'}else{$p.reason}
    $ui.Loss.IsChecked=$false
    $ui.ConfirmRemove.IsChecked=$false
    Set-Visible $ui.Loss ([bool]$p.clipboardWarning)
    Set-Visible $ui.ConfirmRemove ($p.operation -eq 'remove')
    Update-Review
}
function Start-Work([string]$Job) {
    if ($state.busy) {return}
    $params=@{PassThru=$true;Defaults=$true;PlanOnly=($Job -ne 'apply')}
    if($Job -ne 'detect') {
        if ($ui.Remove.IsChecked) { $params.Uninstall=$true }
        elseif ($state.base.full -and !$ui.Update.IsChecked) {
            $params.Reconfigure=($state.base.operation -eq 'update')
            $params.Choices=Collect-Choices
        }
        $params.AdoptExisting=[bool]$ui.Adopt.IsChecked
        $params.ReplaceGlazeConfig=[bool]$ui.Replace.IsChecked
    }
    if($Job -eq 'apply'){
        if($Preview -or !$ui.Next.IsEnabled){return}
        $params.Force=[bool]$ui.ConfirmRemove.IsChecked
        $state.trust=[hashtable]::Synchronized(@{Requested=$false;Reply=[Threading.Tasks.TaskCompletionSource[bool]]::new()})
        $params.TrustPrompt=$state.trust
        $state.finish=[hashtable]::Synchronized(@{Report=$null;Reply=[Threading.Tasks.TaskCompletionSource[object]]::new()})
        $params.FinishPrompt=$state.finish
        Set-Visible $ui.Progress $true
        Set-Visible $ui.Activity $true
        Set-Visible $ui.TrustPanel $false
        $params.AllowClipboardLoss=[bool]$ui.Loss.IsChecked
        $params.ExpectedSignature=$state.plan.signature
        Show-Page 4
        if($params.Force){$ui.Heading.Text='Removing Glaze Desktop'}
    }
    $state.job=$Job
    $state.busy=$true
    Update-Stages
    $ui.Cancel.IsEnabled=$Job -ne 'apply'
    $ui.Back.IsEnabled=$false
    $ui.Next.IsEnabled=$false
    $ui.Scroller.IsEnabled=$Job -eq 'apply'
    $ui.Activity.Text='Checking package and settings...'
    $ui.Log.Clear()
    $state.start=[Diagnostics.Stopwatch]::StartNew()
    $state.worker=[PowerShell]::Create()
    $null=$state.worker.AddCommand("$PSScriptRoot\Install.ps1").AddParameters($params)
    $state.index=0
    $state.task=$state.worker.BeginInvoke()
    $timer.Start()
}
function Set-ResultGuides($Plan,[switch]$Installed) {
    $manual=@()
    foreach ($browser in 'Chrome','Edge') {
        $button=$ui["Finish$browser"]
        $entry=$Plan.browsers | Where-Object Browser -eq $browser
        $show=($Installed -or $Plan.status -in 'complete','partial') -and $Plan.operation -ne 'remove' -and
            $entry -and $entry.Selected -and $entry.Installed -and $entry.Mode -eq 'unpacked' -and
            ($Installed -or $Plan.components[$browser] -eq 'pending') -and (Test-GuideFolder $Plan.extensionFolder)
        Set-Visible $button $show
        if ($show) {
            $button.Tag=$browser
            $manual+=$browser
        }
    }
    $state.hasGuides=$manual.Count -gt 0
    Set-Visible $ui.GuideLinks $state.hasGuides
    if ($state.hasGuides) {
        $ui.ExtensionNote.Text="Follow the guide for $($manual -join ' and ') in each profile you use. When asked to load an unpacked extension, choose the folder below."
        $ui.ExtensionPath.Text=$Plan.extensionFolder
        $ui.CopyFolder.Content='Copy path'
    }
}
function Show-Result($p) {
    $state.revisit=$false
    $state.result=$p
    Set-ResultGuides $p
    if ($state.hasGuides) { Show-Page 5 } else { Show-Finish }
}
function Show-Finish {
    $p=$state.result
    Show-Page 6
    $pending=$p.status -eq 'partial' -and $p.browserStepsOnly
    $state.failed=!$pending -and $p.status -notin 'complete','removed'
    $ui.Heading.Text=switch($p.status){
        'complete' {'Your desktop is ready'}
        'removed' {'Glaze Desktop removed'}
        'partial' {'Some steps need attention'}
        'reboot-needed' {'Restart Windows to continue'}
        'restored' {'Previous files restored'}
        default {'Setup could not finish'}
    }
    if($pending){
        $ui.Heading.Text='Glaze is installed'
        $ui.Lead.Text='Try Alt+Space and search for a tab with ^ followed by part of its title. Browser setup must be verified in each profile.'
    }
    if($p.status -eq 'removed'){$ui.Lead.Text='Your settings and history are still on this PC. Sign out to stop GlazeWM.'}
    if($state.failed){
        $ui.Lead.Text='Review the details below. You can close setup or check this PC again.'
        $ui.Next.Content='_Check again'
        Set-Visible $ui.Cancel $true
    }
    Set-Visible $ui.StartupCard $state.awaitingStartup
    $ui.ResultDetails.IsExpanded=!$state.awaitingStartup
    if($state.awaitingStartup){
        $ui.Heading.Text='Glaze is installed'
        $ui.Lead.Text='Choose how you want to start GlazeWM.'
        Set-Visible $ui.StartNowPanel $state.finish.CanStart
        Update-StartupChoices
    }
    Set-Visible $ui.Extras (!$state.awaitingStartup -and !$state.failed -and $p.operation -ne 'remove' -and $p.full)
    $ui.Result.Text=@(
        if($p.reason){$p.reason}
        if($state.hasGuides){'Choose Extensions in the sidebar to reopen the guides.'}
        if($p.recovery -and $state.failed){$p.recovery}
        foreach($key in $p.components.Keys) {"$key    $($p.components[$key])"}
        if($p.status -eq 'complete'){'Run GUI Installer.exe again to change options or uninstall.'}
    ) -join [Environment]::NewLine
}
function Update-StartupChoices {
    if(!$state.awaitingStartup -or $state.page -ne 6){return}
    $start=$state.finish.CanStart -and $ui.NowYes.IsChecked
    $ui.Next.Content=if($start){'_Start GlazeWM'}else{'_Done'}
    $ui.Next.IsEnabled=!$state.busy -and (!$state.finish.CanStart -or $ui.NowYes.IsChecked -or $ui.NowNo.IsChecked)
    $ui.StartTip.Text=if(!$state.finish.CanStart){'GlazeWM is already running.'}
        elseif($start){'Setup will close before tiling begins. Use Alt+Space to open the launcher.'}
        elseif($ui.NowNo.IsChecked){'Start GlazeWM later from the Windows Start menu.'}
        else{'Choose when to start. Setup will leave your windows alone until then.'}
}
function Show-StartupChoices {
    $timer.Stop()
    $state.busy=$false
    $state.awaitingStartup=$true
    $ui.Back.IsEnabled=$true
    $ui.Scroller.IsEnabled=$true
    $ui.StartupYes.IsChecked=[bool]$state.finish.SignIn
    $ui.StartupNo.IsChecked=!$state.finish.SignIn
    $ui.NowYes.IsChecked=$false
    $ui.NowNo.IsChecked=$false
    Show-Result $state.finish.Report
}
function Submit-StartupChoices([switch]$Dismiss) {
    if(!$state.awaitingStartup -or $state.busy){return}
    $answer=$null
    if(!$Dismiss){
        Update-StartupChoices
        if(!$ui.Next.IsEnabled -or $state.page -ne 6){return}
        $answer=@{SignIn=[bool]$ui.StartupYes.IsChecked;StartNow=($state.finish.CanStart -and $ui.NowYes.IsChecked)}
    }
    $state.awaitingStartup=$false
    $state.busy=$true
    $state.job='finish'
    if(!$Dismiss){$window.Hide()}
    $null=$state.finish.Reply.TrySetResult($answer)
    $timer.Start()
}
function Update-TrustPrompt {
    $ask=$state.trust
    if (!$ask -or !$ask.Requested -or $ask.Reply.Task.IsCompleted -or $ui.TrustPanel.Visibility -eq 'Visible'){return}
    $ui.Trust.IsChecked=$false
    $ui.TrustContinue.IsEnabled=$false
    $ui.Heading.Text='Review certificate repair'
    $ui.Lead.Text='Setup is paused. If you do not respond within 30 minutes, setup will stop.'
    Set-Visible $ui.Progress $false
    Set-Visible $ui.Activity $false
    Set-Visible $ui.TrustPanel $true
    $ui.Scroller.ScrollToTop()
    $null=$ui.Trust.Focus()
}
function Complete-TrustPrompt([bool]$Allow){
    if(!$state.trust -or !$state.trust.Requested -or ($Allow -and !$ui.Trust.IsChecked)){return}
    $null=$state.trust.Reply.TrySetResult($Allow)
    Set-Visible $ui.TrustPanel $false
    Set-Visible $ui.Activity $true
    Set-Visible $ui.Progress $true
    $ui.Heading.Text=$titles[4]
    $ui.Lead.Text=$intro[4]
}
$timer=[Windows.Threading.DispatcherTimer]::new()
$timer.Interval=[TimeSpan]::FromMilliseconds(160)
$timer.Add_Tick({
    $worker=$state.worker
    $ui.BusyText.Text='Working   '+$state.start.Elapsed.ToString('m\:ss')
    while($state.index -lt $worker.Streams.Information.Count) {
        $msg=$worker.Streams.Information[$state.index].MessageData.ToString()
        $state.index++
        $ui.Log.AppendText($msg+[Environment]::NewLine)
        $ui.Activity.Text=$msg
        $ui.Log.ScrollToEnd()
    }
    if (!$state.task.IsCompleted){
        if($state.job -eq 'apply' -and $state.finish.Report){Show-StartupChoices}
        else{Update-TrustPrompt}
        return
    }
    $state.finish=$null
    $state.trust=$null
    Set-Visible $ui.TrustPanel $false
    $timer.Stop()
    $state.busy=$false
    $ui.Scroller.IsEnabled=$true
    $ui.Back.IsEnabled=$true
    $ui.Cancel.IsEnabled=$true
    try {
        $items=@($worker.EndInvoke($state.task))
        if (!$items.Count){throw ($worker.Streams.Error -join ' ')}
        $result=$items[$items.Count-1]
        foreach($warning in $worker.Streams.Warning){$ui.Log.AppendText($warning.ToString()+[Environment]::NewLine)}
        switch ($state.job) {
            'detect' {Show-Detection $result}
            'review' {Show-Review $result}
            'apply' {Show-Result $result}
            'finish' {
                if($result.status -eq 'complete' -or ($result.status -eq 'partial' -and $result.browserStepsOnly)){
                    $state.worker=$null
                    $window.Close()
                }else{
                    $state.hasGuides=$false
                    $state.result=$result
                    Show-Finish
                    $window.Show()
                }
            }
        }
    }catch{
        $state.failed=$true
        $state.hasGuides=$false
        $state.revisit=$false
        Show-Page 6
        Set-Visible $ui.StartupCard $false
        $ui.ResultDetails.IsExpanded=$true
        if(!$window.IsVisible){$window.Show()}
        $ui.Heading.Text='Setup could not continue'
        $ui.Lead.Text='Check the details, then retry or close this window.'
        $ui.Result.Text=$_.Exception.Message
        $ui.Next.Content='_Retry'
        Set-Visible $ui.Cancel $true
        Set-Visible $ui.GuideLinks $false
        Set-Visible $ui.Extras $false
    } finally {$worker.Dispose();$state.worker=$null}
})
foreach ($i in 0..($pages.Count-1)){
    $line=[Windows.Controls.Button]::new()
    $line.Style=$window.FindResource('Stage')
    $line.Tag=$i
    $line.Add_Click({
        if(!$this.IsEnabled -or $state.busy){return}
        if($this.Tag -eq 3){Start-Work review}else{Show-Page $this.Tag}
    })
    $line.FontSize=15
    $null=$ui.Steps.Children.Add($line)
}
foreach ($h in 34..52){$null=$ui.HeightBox.Items.Add("$h px")}
foreach ($key in $names.Keys){
    $box=[Windows.Controls.CheckBox]::new()
    $box.Margin='0,2,0,2'
    $box.Content=$names[$key]
    $box.Tag=$key
    $box.Add_GotKeyboardFocus({$state.feature=$this.Tag;Update-Example})
    $box.Add_Click({$state.feature=$this.Tag;Update-Example})
    $boxes[$key]=$box
    $parent=if($key -in 'Chrome','Edge'){$ui["${key}Row"]}else{$ui.Options}
    $null=$parent.Children.Add($box)
}
foreach ($key in 'Recommended','All','None','Undo'){
    $ui[$key].Add_Click({Apply-Preset $this.Name})
}
foreach ($key in 'StyleBox','HeightBox'){
    $ui[$key].Add_SelectionChanged({$state.feature='zebar';Update-Example})
}
foreach ($key in 'Adopt','Replace','Configure','Update','Remove'){$ui[$key].Add_Click({Update-Check})}
foreach ($key in 'Loss','ConfirmRemove'){$ui[$key].Add_Click({Update-Review})}
foreach($choice in $ui.StartupYes,$ui.StartupNo,$ui.NowYes,$ui.NowNo){
    $choice.Add_Click({Update-StartupChoices})
}
$ui.Next.Add_Click({
    switch($state.page){
        0 {if($state.base){Show-Page 1}else{Start-Work detect}}
        1 {
            if ($state.base.status -eq 'blocked'){Start-Work detect}
            elseif ($ui.Configure.IsChecked -and $state.base.full){Show-Page 2}
            else {Start-Work review}
        }
        2 {Start-Work review}
        3 {Start-Work apply}
        5 {if($state.revisit){$window.Close()}else{Show-Finish}}
        6 {if($state.awaitingStartup){Submit-StartupChoices}elseif($state.failed){Start-Work detect}else{$window.Close()}}
    }
})
$ui.InstalledGuides.Add_Click({
    $state.revisit=$true
    Show-Page 5
})
$ui.Back.Add_Click({
    if($state.page -eq 5 -and $state.revisit){$state.revisit=$false;Show-Page 1}
    elseif($state.page -eq 3 -and (!$ui.Configure.IsChecked -or !$state.base.full)){Show-Page 1}
    else {Show-Page ($state.page-1)}
})
$ui.Cancel.Add_Click({$window.Close()})
$window.Add_Closing({
    if ($state.awaitingStartup){$_.Cancel=$true;Submit-StartupChoices -Dismiss;return}
    if ($state.busy -and $state.job -in 'apply','finish'){$_.Cancel=$true;return}
    $timer.Stop()
    if($state.worker){$state.worker.Stop();$state.worker.Dispose()}
})
foreach ($browser in 'Chrome','Edge') {
    $ui["Finish$browser"].Add_Click({Show-ExtensionGuide $window $this.Tag $ui.ExtensionPath.Text})
}
$ui.CopyFolder.Add_Click({
    if(!(Test-GuideFolder $ui.ExtensionPath.Text)){
        $ui.ExtensionNote.Text='The installed folder is missing. Run setup again with your browser selected.'
        $this.Content='Missing folder'
        return
    }
    try{[Windows.Clipboard]::SetText($ui.ExtensionPath.Text);$this.Content='Copied'}
    catch{$null=$ui.ExtensionPath.Focus();$ui.ExtensionPath.SelectAll();$this.Content='Press Ctrl+C'}
})
$ui.Trust.Add_Click({$ui.TrustContinue.IsEnabled=[bool]$ui.Trust.IsChecked})
$ui.TrustContinue.Add_Click({Complete-TrustPrompt $true})
$ui.TrustStop.Add_Click({Complete-TrustPrompt $false})
$ui.Diagnostics.Add_Click({Start-Process -FilePath "$PSScriptRoot\diagnostics\Check-GlazeInstall.cmd" -WindowStyle Normal})
function Send-SetupCommand([string]$Command){
    $pipe=[IO.Pipes.NamedPipeClientStream]::new('.','GlazeLauncher','Out')
    try {
        $pipe.Connect(1500)
        $data=[Text.Encoding]::UTF8.GetBytes("$Command`n")
        $pipe.Write($data,0,$data.Length)
    }catch{[void][Windows.MessageBox]::Show('Open GlazeLauncher from the Start menu and try again.')}
    finally{$pipe.Dispose()}
}
$ui.Settings.Add_Click({Send-SetupCommand settings})
$ui.Help.Add_Click({Send-SetupCommand help})
Show-Page 0
if ($MyInvocation.InvocationName -ne '.') {
    # A modal ShowDialog returns on Hide. Keep the dispatcher running while the
    # hidden worker verifies startup so failures can reopen the wizard.
    $frame=[Windows.Threading.DispatcherFrame]::new()
    $window.Add_Closed({$frame.Continue=$false})
    $window.Show()
    [Windows.Threading.Dispatcher]::PushFrame($frame)
}
