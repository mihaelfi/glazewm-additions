#requires -Version 5.1
# Offline WPF front end. Every review and execution goes through Install.ps1.
[CmdletBinding()]
param([switch] $Preview)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
[xml]$layout = [IO.File]::ReadAllText("$PSScriptRoot\Wizard.xaml")
$window = [Windows.Markup.XamlReader]::Load([Xml.XmlNodeReader]::new($layout))
$ui = @{}
foreach ($n in $layout.SelectNodes('//*[@Name]')) {
    $id = $n.GetAttribute('Name')
    $ui[$id] = $window.FindName($id)
}
$window.MaxHeight = [Windows.SystemParameters]::WorkArea.Height
$window.MaxWidth = [Windows.SystemParameters]::WorkArea.Width
$pages = 'Welcome','Check','Choose','Review','Run','Finish'
$labels = 'Welcome','This PC','Features','Review','Install','Finish'
$titles = 'Make your desktop yours','Check this PC','Choose your features','Review your choices','Setting up Glaze','Your desktop is ready'
$intro = @(
    'Switch windows, launch apps and find files from one search box.',
    'Setup checks your computer and the offline package before making changes.',
    'GlazeWM and the launcher are included. Select or focus an option to see an example.',
    'Review what will change. Go back to adjust your selections.',
    'Keep this window open. Check for Windows approval prompts during installation.',
    'Try Alt+Space, type an app name and press Ctrl+1 to open the first result.'
)
$buttons = '_Check this PC','_Continue','_Review','_Install','','_Done'
$state = @{page=0; busy=$false; plan=$null; base=$null; feature='zebar'; prev=$null; loading=$false; worker=$null; failed=$false}
$boxes = [ordered]@{}
$names = [ordered]@{
    zebar='Zebar status bar';index='Index files on this drive';clipboard='Clipboard history'
    browserTabs='Local browser tab search';Chrome='Chrome extension';Edge='Edge extension'
    vscodeExtension='VS Code integration';autostart='Start when I sign in'
}
function Set-Visible($Control, [bool]$Visible) {
    $Control.Visibility = if ($Visible) { 'Visible' } else { 'Collapsed' }
}
function Show-Page([int]$Index) {
    $state.page=$Index
    for($i=0;$i -lt $pages.Count;$i++) {
        Set-Visible $ui[$pages[$i]] ($i -eq $Index)
        $line=$ui.Steps.Children[$i]
        $line.Foreground=if($i -eq $Index){'#8AF4DD'}elseif($i -lt $Index){'#CEE2E8'}else{'#AFC3DA'}
        $line.FontWeight=if($i -eq $Index){'Bold'}else{'Normal'}
        $line.Text=('{0:00}    {1}' -f ($i+1),$labels[$i])
    }
    $ui.Kicker.Text="STEP $($Index+1) OF 6"
    $ui.Heading.Text=$titles[$Index]
    $ui.Lead.Text=$intro[$Index]
    $ui.Next.Content=$buttons[$Index]
    $ui.Next.IsEnabled=$true
    Set-Visible $ui.Next ($Index -ne 4)
    Set-Visible $ui.Back ($Index -in 1,2,3)
    Set-Visible $ui.Cancel ($Index -lt 4)
    Set-Visible $ui.LogPanel ($Index -ge 3)
    $ui.Scroller.ScrollToTop()
    $ui.BusyText.Text=''
    if ($Index -eq 1) { Update-Check }
    if ($Index -eq 2) { Update-Example }
}
function Update-Check {
    $b=$state.base
    if (!$b) { return }
    $ui.Next.IsEnabled= !$state.busy -and $b.status -ne 'blocked' -and (!$b.unmanaged -or $ui.Adopt.IsChecked) -and (!$b.existingConfig -or $ui.Replace.IsChecked)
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
            if($on){"^budget|> Budget   $key tab";'Switch directly to open tabs. The extension can read tab details and capture previews. Manual loading may be needed in each profile.'}
            else{"$key|> Open browser"; 'Use the regular browser window. The local tab search switch works separately.'}
        }
        'vscodeExtension' {
            if($on){'readme|> README.md   VS Code'; 'Find an open editor tab or recent project and jump to it. Reload existing editor windows after setup.'}
            else{'code|> Visual Studio Code'; 'Launch the editor without installing the integration.'}
        }
        'autostart' {
            if($on){'Sign in   >   Alt+Space'; 'GlazeWM starts your chosen desktop tools after Windows sign-in.'}
            else{'Start   >   GlazeWM'; 'Open GlazeWM manually. Use the GlazeLauncher shortcut to start just the launcher.'}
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
                $boxes[$key].IsChecked=($Preset -eq 'All' -or ($Preset -eq 'Recommended' -and $key -in 'zebar','browserTabs','autostart','vscodeExtension'))
            }
        }
    }
    $state.prev=$old
    $ui.Undo.IsEnabled=$true
    Update-Example
}
function Show-Detection($Plan) {
    $state.base=$Plan
    $ui.Build.Text="Windows x64    $($Plan.version)"
    $ui.Machine.Text=@(
        if ($Plan.mediaVerified) { "Offline package verified   /   $($Plan.version)" }
        if ($Plan.current) {
            if ($Plan.operation -eq 'update') { 'Managed desktop detected' }
            elseif ($Plan.existingConfig -or $Plan.unmanaged) {'Existing desktop files detected'}
            else {'New installation for this Windows account'}
            "$($Plan.availableMB) MB free on the profile drive   /   $($Plan.payloadMB) MB in package"
        }
        foreach ($p in $Plan.prerequisites) {
            "$($p.name)  $($p.version)    " + $(if($p.installed){'Already installed'}else{'Requires administrator approval'})
        }
        foreach ($b in $Plan.browsers) {
            "$($b.Browser)    " + $(if(!$b.Installed){'Not installed'}elseif($b.Mode -eq 'blocked'){$b.Reasons -join ', '}elseif($b.Mode -eq 'force'){'Policy candidate'}else{'Load unpacked manually'})
        }
        if ($Plan.editor) {'VS Code integration available'}else{'No compatible VS Code detected'}
    ) -join [Environment]::NewLine
    $ui.Notice.Text=@($Plan.reason,$Plan.recovery) -join ' '
    Set-Visible $ui.Maintenance ($Plan.operation -eq 'update' -and $Plan.full)
    Set-Visible $ui.Replace $Plan.existingConfig
    Set-Visible $ui.Adopt $Plan.unmanaged
    $ui.Adopt.IsChecked=$false
    $ui.Replace.IsChecked=$false
    $ui.Configure.IsChecked=$true
    if ($Plan.current) {
        $ui.Undo.IsEnabled=$false
        $disabled=@()
        foreach($key in 'Chrome','Edge','vscodeExtension'){
            $box=$boxes[$key]
            $why=''
            if($key -eq 'vscodeExtension'){
                if(!$Plan.editor){$why='VS Code needs a compatible installation.'}
            }else{
                $b=$Plan.browsers | Where-Object Browser -eq $key
                if(!$b -or !$b.Installed){$why="$key is not installed."}
                elseif($b.Mode -eq 'blocked'){$why="$key is blocked. $($b.Reasons -join ' ')"}
            }
            $box.IsEnabled=!$why
            $box.ToolTip=$why
            if($why){$disabled+=$why}
        }
        $ui.BarControls.IsEnabled=!$Plan.barPreferences
        if($Plan.barPreferences){$disabled+='Existing bar appearance is kept. Adjust it in Zebar.'}
        $ui.Unavailable.Text=$disabled -join ' '
        Set-Choices $Plan.current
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
            if($p.full){'GlazeWM  +  GlazeLauncher  /  Alt+Space opens search'}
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
    $ui.Trust.IsChecked=$false
    $ui.ConfirmRemove.IsChecked=$false
    Set-Visible $ui.Loss ([bool]$p.clipboardWarning)
    Set-Visible $ui.Trust ($p.operation -ne 'remove' -and $p.full)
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
        $params.ApproveTrustRepair=[bool]$ui.Trust.IsChecked
        $params.AllowClipboardLoss=[bool]$ui.Loss.IsChecked
        $params.ExpectedSignature=$state.plan.signature
        Show-Page 4
        if($params.Force){$ui.Heading.Text='Removing Glaze Desktop'}
    }
    $state.job=$Job
    $state.busy=$true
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
function Show-Result($p) {
    Show-Page 5
    $state.failed=$p.status -notin 'complete','removed'
    $ui.Heading.Text=switch($p.status){
        'complete' {'Your desktop is ready'}
        'removed' {'Glaze Desktop removed'}
        'partial' {'Some steps need attention'}
        'reboot-needed' {'Restart Windows to continue'}
        'restored' {'Previous files restored'}
        default {'Setup could not finish'}
    }
    if($p.status -eq 'removed'){$ui.Lead.Text='Your settings and history are still on this PC. Sign out to stop GlazeWM.'}
    if($state.failed){
        $ui.Lead.Text='Review the details below. You can close setup or check this PC again.'
        $ui.Next.Content='_Check again'
        Set-Visible $ui.Cancel $true
    }
    Set-Visible $ui.Extras ($p.status -in 'complete','partial' -and $p.operation -ne 'remove' -and $p.full)
    $ui.Result.Text=@(
        if($p.reason){$p.reason}
        if($p.recovery){$p.recovery}
        foreach($key in $p.components.Keys) {"$key    $($p.components[$key])"}
        if($p.status -eq 'complete'){'Run Setup.cmd again to change options or uninstall.'}
    ) -join [Environment]::NewLine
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
    if (!$state.task.IsCompleted){return}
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
        }
    }catch{
        $state.failed=$true
        Show-Page 5
        $ui.Heading.Text='Setup could not continue'
        $ui.Lead.Text='Check the details, then retry or close this window.'
        $ui.Result.Text=$_.Exception.Message
        $ui.Next.Content='_Retry'
        Set-Visible $ui.Cancel $true
        Set-Visible $ui.Extras $false
    } finally {$worker.Dispose();$state.worker=$null}
})
foreach ($i in 0..5){
    $line=[Windows.Controls.TextBlock]::new()
    $line.Margin='1,0,0,23'
    $line.FontSize=15
    $null=$ui.Steps.Children.Add($line)
}
foreach ($h in 34..52){$null=$ui.HeightBox.Items.Add("$h px")}
foreach ($key in $names.Keys){
    $box=[Windows.Controls.CheckBox]::new()
    $box.Content=$names[$key]
    $box.Tag=$key
    $box.Add_GotKeyboardFocus({$state.feature=$this.Tag;Update-Example})
    $box.Add_Click({$state.feature=$this.Tag;Update-Example})
    $boxes[$key]=$box
    $null=$ui.Options.Children.Add($box)
}
foreach ($key in 'Recommended','All','None','Undo'){
    $ui[$key].Add_Click({Apply-Preset $this.Name})
}
foreach ($key in 'StyleBox','HeightBox'){
    $ui[$key].Add_SelectionChanged({$state.feature='zebar';Update-Example})
}
foreach ($key in 'Adopt','Replace'){$ui[$key].Add_Click({Update-Check})}
foreach ($key in 'Loss','ConfirmRemove'){$ui[$key].Add_Click({Update-Review})}
$ui.Next.Add_Click({
    switch($state.page){
        0 {Start-Work detect}
        1 {
            if ($state.base.status -eq 'blocked'){Start-Work detect}
            elseif ($ui.Configure.IsChecked -and $state.base.full){Show-Page 2}
            else {Start-Work review}
        }
        2 {Start-Work review}
        3 {Start-Work apply}
        5 {if($state.failed){Start-Work detect}else{$window.Close()}}
    }
})
$ui.Back.Add_Click({
    if($state.page -eq 3 -and (!$ui.Configure.IsChecked -or !$state.base.full)){Show-Page 1}
    else {Show-Page ($state.page-1)}
})
$ui.Cancel.Add_Click({$window.Close()})
$window.Add_Closing({
    if ($state.busy -and $state.job -eq 'apply'){$_.Cancel=$true;return}
    $timer.Stop()
    if($state.worker){$state.worker.Stop();$state.worker.Dispose()}
})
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
$null=$window.ShowDialog()
