#requires -Version 5.1
# Local WPF walkthrough. This does not automate a browser or change browser policy.
function Set-GuideVisibility($Item, [bool]$Visible) {
    $Item.Visibility = if ($Visible) { 'Visible' } else { 'Collapsed' }
}

function Set-GuideMotion($Element, $Property, [double]$Start, [double]$End, [int]$Delay, [int]$Duration, [bool]$Animate) {
    $Element.BeginAnimation($Property,$null)
    $Element.SetValue($Property,$End)
    if (!$Animate) { return }
    $anim = [Windows.Media.Animation.DoubleAnimation]::new()
    $anim.From=$Start
    $anim.To=$End
    $anim.BeginTime=[TimeSpan]::FromMilliseconds($Delay)
    $anim.Duration=[TimeSpan]::FromMilliseconds($Duration)
    $anim.EasingFunction=[Windows.Media.Animation.QuadraticEase]::new()
    $anim.EasingFunction.EasingMode='EaseInOut'
    $Element.SetValue($Property,$Start)
    $Element.BeginAnimation($Property,$anim)
}

function Set-GuideStep($Guide, [int]$Index, [switch]$Play) {
    $Guide.Timer.Stop()
    $Guide.Index=$Index
    $ui=$Guide.UI
    $step=$Guide.Steps[$Index]
    $last=$Index -eq ($Guide.Steps.Count-1)
    $playing=$Play -and $Guide.Motion
    $edge=$Guide.Browser -eq 'Edge'
    $ui.Count.Text="STEP $($Index+1) OF $($Guide.Steps.Count)"
    $ui.Previous.IsEnabled=$Index -gt 0
    Set-GuideVisibility $ui.Dismiss (!$last)
    $ui.Advance.Content=if ($last) {'_Done'} else {'_Next'}
    $ui.Play.Content=if ($playing) {'_Pause'} elseif ($last) {'Re_play'} else {'_Play'}
    $ui.Note.Text=$step.Note
    $ui.Heading.Text=$step.Title
    $ui.Instruction.Text=$step.Text
    $ui.Value.Text=$step.Value
    $ui.Copy.IsEnabled=$true
    $ui.Copy.Content=if ($step.Kind -eq 'folder') {'Copy folder _path'} else {'Copy _address'}
    $ui.Value.SetValue([Windows.Automation.AutomationProperties]::NameProperty,$step.Title)
    Set-GuideVisibility $ui.CopyRow ([bool]$step.Value)
    Set-GuideVisibility $ui.BrowserArt ($step.Kind -in 'address','developer','load')
    Set-GuideVisibility $ui.FolderArt ($step.Kind -eq 'folder')
    Set-GuideVisibility $ui.SearchArt ($step.Kind -eq 'search')
    Set-GuideVisibility $ui.Tools ($step.Kind -eq 'load')
    Set-GuideVisibility $ui.Toggle ($step.Kind -in 'developer','load')
    Set-GuideVisibility $ui.PageCards (!$Guide.Managed -and ($step.Kind -eq 'address' -or ($step.Kind -eq 'developer' -and !$edge)))
    Set-GuideVisibility $ui.PolicyCard ($Guide.Managed -and $step.Kind -eq 'address')
    $ui.AddressBox.BorderBrush=if ($step.Kind -eq 'address') {'#088779'} else {'Transparent'}
    $ui.SwitchBox.BorderBrush=if ($step.Kind -eq 'developer') {'#088779'} else {'Transparent'}
    $ui.BrowserHint.Text=switch ($step.Kind) {
        'address' {'Check the current profile for GlazeLauncher.'}
        'developer' {'Developer mode reveals the Load unpacked button.'}
        default {'Choose the folder containing manifest.json.'}
    }
    # Each diagram is schematic. The browser can move controls when the window narrows.
    [Windows.Controls.Canvas]::SetLeft($ui.Toggle,$(if ($edge) {45} else {399}))
    [Windows.Controls.Canvas]::SetTop($ui.Toggle,$(if ($edge) {128} else {64}))
    [Windows.Controls.Canvas]::SetLeft($ui.Tools,$(if ($edge) {245} else {45}))
    $x,$y=$step.Target
    Set-GuideMotion $ui.Pointer ([Windows.Controls.Canvas]::LeftProperty) 308 $x 120 900 $playing
    Set-GuideMotion $ui.Pointer ([Windows.Controls.Canvas]::TopProperty) 179 $y 120 900 $playing
    Set-GuideMotion $ui.Pulse ([Windows.UIElement]::OpacityProperty) 0 1 960 180 $playing
    Set-GuideMotion $ui.Thumb ([Windows.Controls.Canvas]::LeftProperty) 126 145 1100 260 ($playing -and $step.Kind -eq 'developer')
    if ($playing) { $Guide.Timer.Start() }
}

function Test-GuideFolder([string]$Folder) {
    return $Folder -and (Test-Path -LiteralPath (Join-Path $Folder 'manifest.json') -PathType Leaf)
}

function New-ExtensionGuide {
    param([ValidateSet('Chrome','Edge')] [string]$Browser, [switch]$Managed, [switch]$ReducedMotion, [string]$Folder)
    [xml]$layout=[IO.File]::ReadAllText("$PSScriptRoot\BrowserGuide.xaml")
    $dialog=[Windows.Markup.XamlReader]::Load([Xml.XmlNodeReader]::new($layout))
    $dialog.MaxHeight=[Windows.SystemParameters]::WorkArea.Height
    $dialog.MaxWidth=[Windows.SystemParameters]::WorkArea.Width
    $ui=@{}
    foreach($node in $layout.SelectNodes('//*[@Name]')){
        $name=$node.GetAttribute('Name')
        $ui[$name]=$dialog.FindName($name)
    }
    $address=$Browser.ToLowerInvariant()+'://extensions'
    if (!$Managed -and !(Test-GuideFolder $Folder)) { throw 'The installed extension folder is missing. Run setup again with the browser selected.' }
    $ui.Caption.Text="$($Browser.ToUpperInvariant())   /   EXTENSION GUIDE"
    $dialog.Title="$Browser extension guide"
    $ui.Address.Text=$address
    $ui.TabLabel.Text="$Browser tab"
    $steps=@(
        @{
            Kind='address'; Title="Open the $Browser extensions page"; Target=311,36; Value=$address
            Text="In your $Browser profile, press Ctrl+L, paste the address below and press Enter."
            Note=if($Managed){'Restart the browser after setup. If the extension is missing or disabled, check with IT.'}
                 else{'If GlazeLauncher is already enabled, skip to the tab test. Continue only if your organization allows unpacked extensions.'}
        }
        if (!$Managed) {
            @{
                Kind='developer'; Title='Turn on Developer mode'; Value=''
                Target=if($Browser -eq 'Edge'){192,146}else{545,83}
                Text='Find Developer mode on the extensions page and turn it on. The switch may move when you resize the window.'
                Note='If the switch is missing or locked by policy, stop here and ask IT about GlazeLauncher.'
            }
            @{
                Kind='load'; Title='Choose Load unpacked'; Value=''
                Target=if($Browser -eq 'Edge'){368,158}else{168,158}
                Text='Click Load unpacked to open the folder picker. Leave Developer mode on for this profile.'
                Note='Already using an older copy? Save its settings and disable the old unpacked extension before loading this one.'
            }
            @{
                Kind='folder'; Title='Select the installed extension folder'; Target=524,194; Value=$folder
                Text='In the folder picker, press Ctrl+L, paste this path and press Enter. Then choose Select Folder.'
                Note='This is the installed folder containing manifest.json. Keep it in place for future updates.'
            }
        }
        @{
            Kind='search'; Title='Test tabs after starting GlazeWM'; Target=529,142; Value=''
            Text="Return to setup and finish the installation. Once GlazeWM is running, open a tab in $Browser, press Alt+Space and type ^ followed by part of its title."
            Note=if($Managed){'If the tab is missing, ask IT to check the extension and native messaging host.'}
                 else{'Try this in each profile you use. If a tab is missing, confirm GlazeLauncher is enabled in that profile and check the installation from setup.'}
        }
    )
    $guide=@{UI=$ui; Window=$dialog; Browser=$Browser; Managed=[bool]$Managed; Steps=$steps; Index=0
        Motion=(!$ReducedMotion -and [Windows.SystemParameters]::ClientAreaAnimation)
        Timer=[Windows.Threading.DispatcherTimer]::new()}
    $guide.Timer.Interval=[TimeSpan]::FromSeconds(5)
    foreach ($control in $ui.Play,$ui.Advance,$ui.Previous,$ui.Copy,$dialog,$guide.Timer) { $control.Tag=$guide }
    $guide.Timer.Add_Tick({
        $g=$this.Tag
        if ($g.Index -eq ($g.Steps.Count-1)) { Set-GuideStep $g $g.Index }
        else { Set-GuideStep $g ($g.Index+1) -Play }
    })
    $ui.Play.Add_Click({
        $g=$this.Tag
        if ($g.Timer.IsEnabled) { Set-GuideStep $g $g.Index }
        elseif ($g.Index -eq ($g.Steps.Count-1)) { Set-GuideStep $g 0 -Play }
        else { Set-GuideStep $g $g.Index -Play }
    })
    $ui.Previous.Add_Click({$g=$this.Tag; Set-GuideStep $g ($g.Index-1)})
    $ui.Advance.Add_Click({
        $g=$this.Tag
        if ($g.Index -eq ($g.Steps.Count-1)) { $g.Window.Close() }
        else { Set-GuideStep $g ($g.Index+1) }
    })
    $ui.Copy.Add_Click({
        $g=$this.Tag
        Set-GuideStep $g $g.Index
        try {
            if ($g.Steps[$g.Index].Kind -eq 'folder' -and !(Test-GuideFolder $g.UI.Value.Text)) {
                $g.UI.Note.Text='The installed folder is missing. Run setup again with this browser selected.'
                $this.IsEnabled=$false
                return
            }
            [Windows.Clipboard]::SetText($g.UI.Value.Text)
            $this.Content='Copied'
        } catch {
            $null=$g.UI.Value.Focus()
            $g.UI.Value.SelectAll()
            $this.Content='Press Ctrl+C'
        }
    })
    $dialog.Add_PreviewKeyDown({if ($_.Key -eq 'Escape') { $_.Handled=$true; $this.Close() }})
    $dialog.Add_Closed({$this.Tag.Timer.Stop()})
    Set-GuideVisibility $ui.Play $guide.Motion
    Set-GuideStep $guide 0
    return $guide
}

function Show-ExtensionGuide($Owner, [string]$Browser, [string]$Folder) {
    if (!(Test-GuideFolder $Folder)) {
        [void][Windows.MessageBox]::Show($Owner,'The installed folder is missing. Run setup again with this browser selected.','Glaze Desktop Setup')
        return
    }
    $guide=New-ExtensionGuide -Browser $Browser -Folder $Folder
    $guide.Window.Owner=$Owner
    $null=$guide.Window.ShowDialog()
}
