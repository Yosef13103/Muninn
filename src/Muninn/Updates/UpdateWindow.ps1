# The window shown while Muninn is closed for an update. It only watches the worker
# (install.ps1) through files in the staging folder: it never touches the installation,
# and the update runs the same way when it cannot start or is closed.
param([int]$WorkerId)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase, System.Drawing

$UpdateWindowXaml = @'
<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Title="Muninn update" Width="340" Height="380" WindowStyle="None" AllowsTransparency="True"
        Background="Transparent" ResizeMode="NoResize" WindowStartupLocation="CenterScreen"
        FontFamily="Plus Jakarta Sans, Segoe UI" TextOptions.TextFormattingMode="Display" UseLayoutRounding="True">
  <Window.Resources>
    <Style x:Key="Focus" TargetType="Control">
      <Setter Property="Template"><Setter.Value><ControlTemplate>
        <Rectangle Margin="-3" RadiusX="11" RadiusY="11" Stroke="#B59DF7" StrokeThickness="2"/>
      </ControlTemplate></Setter.Value></Setter>
    </Style>
    <Style x:Key="Btn" TargetType="Button">
      <Setter Property="Foreground" Value="#F8F7FC"/><Setter Property="Background" Value="#242030"/>
      <Setter Property="BorderBrush" Value="#37324A"/><Setter Property="FontSize" Value="12.5"/>
      <Setter Property="FontWeight" Value="SemiBold"/><Setter Property="Padding" Value="16,8"/>
      <Setter Property="Margin" Value="4,0"/><Setter Property="Cursor" Value="Hand"/>
      <Setter Property="FocusVisualStyle" Value="{StaticResource Focus}"/>
      <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button">
        <Grid>
          <Border x:Name="Face" CornerRadius="9" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="1"/>
          <Border x:Name="Shine" CornerRadius="9" Background="#FFFFFF" Opacity="0"/>
          <ContentPresenter Margin="{TemplateBinding Padding}" HorizontalAlignment="Center" VerticalAlignment="Center"/>
        </Grid>
        <ControlTemplate.Triggers>
          <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Shine" Property="Opacity" Value="0.08"/></Trigger>
          <Trigger Property="IsPressed" Value="True"><Setter TargetName="Shine" Property="Opacity" Value="0.16"/></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate></Setter.Value></Setter>
    </Style>
    <Style x:Key="Quiet" TargetType="Button" BasedOn="{StaticResource Btn}">
      <Setter Property="Background" Value="Transparent"/><Setter Property="BorderBrush" Value="Transparent"/>
      <Setter Property="Foreground" Value="#B59DF7"/><Setter Property="FontWeight" Value="Normal"/>
      <Setter Property="FontSize" Value="12"/><Setter Property="Padding" Value="10,4"/>
    </Style>
  </Window.Resources>
  <Grid Margin="20">
    <Border CornerRadius="16" Background="#171420">
      <Border.Effect><DropShadowEffect BlurRadius="26" ShadowDepth="8" Direction="270" Opacity="0.5"/></Border.Effect>
    </Border>
    <Border x:Name="Card" CornerRadius="16" Background="#171420" BorderBrush="#2D2939" BorderThickness="1">
      <Grid>
        <StackPanel VerticalAlignment="Center" HorizontalAlignment="Center">
          <Grid Width="128" Height="128" Margin="0,-12">
          <!-- The mark's own arrows cross the raven at any other angle, so the turning part sits outside the tile. -->
          <Canvas x:Name="Halo">
            <Ellipse Canvas.Left="1.5" Canvas.Top="1.5" Width="125" Height="125" Stroke="#2D2939" StrokeThickness="3"/>
            <Path Stroke="#9B72F5" StrokeThickness="3" StrokeStartLineCap="Round" StrokeEndLineCap="Round" Data="M 64,2.5 A 61.5,61.5 0 0 1 121.8,85.03">
              <Path.RenderTransform><RotateTransform x:Name="Ring" CenterX="64" CenterY="64"/></Path.RenderTransform>
            </Path>
          </Canvas>
        <Viewbox Width="104" Height="104">
            <Canvas Width="100" Height="100">
              <Rectangle x:Name="Tile" Canvas.Left="3" Canvas.Top="3" Width="94" Height="94" RadiusX="23" RadiusY="23" Fill="#7951D0"/>
              <Canvas>
                <Canvas.RenderTransform>
                  <TransformGroup><ScaleTransform ScaleX="0.8" ScaleY="0.8"/><TranslateTransform X="10" Y="10"/></TransformGroup>
                </Canvas.RenderTransform>
                <Path Fill="#F8F7FC" Data="F1 M 69 18 A 37 37 0 0 0 18 69 L 25 65 A 29 29 0 0 1 66 25 L 60 31 L 81 31 L 76 12 Z M 87 58 A 38 38 0 0 1 43 88 L 47 80 A 30 30 0 0 0 79 58 Z">
                    </Path>
                <Canvas>
                  <Canvas.RenderTransform><TranslateTransform x:Name="Hop"/></Canvas.RenderTransform>
                  <Path Fill="#F8F7FC" Data="F0 M 18 69 C 21 51 32 36 48 33 C 60 30 70 34 75 41 C 84 43 91 48 94 55 C 84 51 75 52 68 56 C 60 61 57 71 56 81 L 38 87 C 39 75 45 66 52 60 C 39 65 30 74 25 83 C 24 75 27 67 33 61 Z M 62 40 A 3.3 3.3 0 1 0 62 46.6 A 3.3 3.3 0 1 0 62 40 Z"/>
                  <Ellipse x:Name="Lid" Canvas.Left="58.4" Canvas.Top="39.7" Width="7.2" Height="7.2" Fill="#F8F7FC" Opacity="0"/>
                </Canvas>
              </Canvas>
            </Canvas>
          </Viewbox>
        </Grid>
          <TextBlock x:Name="Heading" Margin="16,20,16,0" FontSize="18" FontWeight="Bold" Foreground="#F8F7FC" TextAlignment="Center" AutomationProperties.LiveSetting="Assertive"/>
          <TextBlock x:Name="Detail" Margin="0,8,0,0" MaxWidth="240" FontSize="12.5" LineHeight="19" Foreground="#AAA5B8" TextAlignment="Center" TextWrapping="Wrap" AutomationProperties.LiveSetting="Polite"/>
          <Border x:Name="Bar" Margin="0,18,0,0" Width="190" Height="4" CornerRadius="2" Background="#2D2939">
            <Border.Clip><RectangleGeometry Rect="0,0,190,4" RadiusX="2" RadiusY="2"/></Border.Clip>
            <Border Width="76" HorizontalAlignment="Left" CornerRadius="2" Background="#9B72F5">
              <Border.RenderTransform><TranslateTransform x:Name="Slide" X="57"/></Border.RenderTransform>
            </Border>
          </Border>
          <StackPanel x:Name="Actions" Margin="0,16,0,0" Orientation="Horizontal" HorizontalAlignment="Center" Visibility="Collapsed">
            <Button x:Name="Again" Style="{StaticResource Btn}" Background="#7951D0" BorderBrush="#7951D0" Content="Try again"/>
            <Button x:Name="Open" Style="{StaticResource Btn}" Content="Open Muninn"/>
          </StackPanel>
          <Button x:Name="ShowLog" Style="{StaticResource Quiet}" Margin="0,8,0,0" HorizontalAlignment="Center" Content="Show log" Visibility="Collapsed"/>
        </StackPanel>
        <Button x:Name="Close" Style="{StaticResource Quiet}" HorizontalAlignment="Right" VerticalAlignment="Top" Margin="0,6,6,0" Padding="8,4" Foreground="#8F8A9E" Content="&#x2715;" IsCancel="True" AutomationProperties.Name="Close"/>
      </Grid>
    </Border>
  </Grid>
</Window>
'@

function New-UpdateWindow([string]$Icon) {
    $window = [Windows.Markup.XamlReader]::Parse($UpdateWindowXaml)
    $ui = @{ Window = $window; Motion = [Windows.SystemParameters]::ClientAreaAnimation }
    foreach ($name in 'Card', 'Tile', 'Halo', 'Ring', 'Hop', 'Lid', 'Heading', 'Detail', 'Bar', 'Slide', 'Actions', 'Again', 'Open', 'ShowLog', 'Close') {
        $ui[$name] = $window.FindName($name)
    }
    $window.Add_MouseLeftButtonDown({ if ($_.ButtonState -eq 'Pressed') { $this.DragMove() } })
    # Read the icon into memory: nothing may keep the installation open while Setup replaces it.
    try {
        $source = [Drawing.Icon]::ExtractAssociatedIcon($Icon)
        try {
            $image = [Windows.Interop.Imaging]::CreateBitmapSourceFromHIcon($source.Handle,
                [Windows.Int32Rect]::Empty, [Windows.Media.Imaging.BitmapSizeOptions]::FromEmptyOptions())
            $image.Freeze()
            $window.Icon = $image
        } finally { $source.Dispose() }
    } catch { }
    return $ui
}

function New-KeyframeAnimation([double]$Seconds, [array]$Frames, [bool]$Repeat) {
    $animation = [Windows.Media.Animation.DoubleAnimationUsingKeyFrames]::new()
    $animation.Duration = [Windows.Duration]::new([TimeSpan]::FromSeconds($Seconds))
    if ($Repeat) { $animation.RepeatBehavior = [Windows.Media.Animation.RepeatBehavior]::Forever }
    foreach ($frame in $Frames) {
        $spline = [Windows.Media.Animation.KeySpline]::new($frame[2], $frame[3], $frame[4], $frame[5])
        $null = $animation.KeyFrames.Add([Windows.Media.Animation.SplineDoubleKeyFrame]::new(
            $frame[1], [Windows.Media.Animation.KeyTime]::FromTimeSpan([TimeSpan]::FromSeconds($frame[0])), $spline))
    }
    return $animation
}

# Windows "Show animations" off keeps every state, just still.
function Set-UpdateMotion($Ui, [string]$State) {
    $angle = [Windows.Media.RotateTransform]::AngleProperty
    $x = [Windows.Media.TranslateTransform]::XProperty
    $y = [Windows.Media.TranslateTransform]::YProperty
    $opacity = [Windows.UIElement]::OpacityProperty
    $Ui.Ring.BeginAnimation($angle, $null)
    $Ui.Hop.BeginAnimation($y, $null)
    $Ui.Slide.BeginAnimation($x, $null)
    $Ui.Lid.BeginAnimation($opacity, $null)
    if (!$Ui.Motion -or $State -eq 'Failed') { return }
    $Ui.Lid.BeginAnimation($opacity, (New-KeyframeAnimation 3.4 @(
        @(3.15, 0, 0, 0, 1, 1), @(3.2, 1, 0, 0, 1, 1), @(3.27, 1, 0, 0, 1, 1), @(3.32, 0, 0, 0, 1, 1)) $true))
    if ($State -eq 'Installing') {
        $Ui.Ring.BeginAnimation($angle, (New-KeyframeAnimation 2 @(, @(2, 360, 0.6, 0, 0.4, 1)) $true))
        $Ui.Slide.BeginAnimation($x, (New-KeyframeAnimation 1.4 @(
            @(0, -84, 0, 0, 1, 1), @(1.4, 198, 0.42, 0, 0.58, 1)) $true))
    } else {
        # The raven hops.
        $Ui.Hop.BeginAnimation($y, (New-KeyframeAnimation 1.1 @(
            @(0.6, 0, 0, 0, 1, 1), @(0.82, -7, 0, 0, 0.58, 1), @(1.1, 0, 0.42, 0, 1, 1)) $false))
    }
}

# Kind: restored (the old version is intact), interrupted (Setup must be run by hand), restart
# (installed, but Muninn did not stay open).
function Set-UpdateState($Ui, [string]$State, [string]$Version, [string]$Kind = 'restored', [bool]$CanRetry = $false, [bool]$Reopens = $true) {
    $Ui.Bar.Visibility = if ($State -eq 'Installing') { 'Visible' } else { 'Collapsed' }
    # Hidden rather than collapsed: the raven stays put when the ring goes.
    $Ui.Halo.Visibility = if ($State -eq 'Installing') { 'Visible' } else { 'Hidden' }
    $failed = $State -eq 'Failed'
    $Ui.Actions.Visibility = $Ui.ShowLog.Visibility = if ($failed) { 'Visible' } else { 'Collapsed' }
    $Ui.Tile.Fill = [Windows.Media.BrushConverter]::new().ConvertFromString($(if ($failed) { '#4A4458' } else { '#7951D0' }))
    switch ($State) {
        'Installing' { $Ui.Heading.Text = 'Updating Muninn'; $Ui.Detail.Text = 'Back in a moment.' }
        'Done' {
            $Ui.Heading.Text = 'All set'
            $Ui.Detail.Text = if ($Reopens) { "Opening Muninn $Version" } else { "Muninn $Version is installed." }
        }
        'Failed' {
            $Ui.Heading.Text = "Update didn't finish"
            $Ui.Detail.Text = switch ($Kind) {
                'interrupted' { 'Run the latest Muninn setup in the same folder to finish it. Your clips and settings are untouched.' }
                'restart' { "The update is installed, but Muninn did not stay open. Your clips and settings are untouched." }
                default { "You still have $Version. Your clips and settings are untouched." }
            }
            $Ui.Again.Visibility = if ($CanRetry) { 'Visible' } else { 'Collapsed' }
            $Ui.Open.Visibility = if ($Kind -ne 'interrupted') { 'Visible' } else { 'Collapsed' }
            $Ui.Again.IsDefault = $CanRetry
            $null = if ($CanRetry) { $Ui.Again.Focus() } else { $Ui.ShowLog.Focus() }
        }
    }
    Set-UpdateMotion $Ui $State
}

function Start-HiddenPowerShell([string]$Arguments, [string]$Folder) {
    $start = [Diagnostics.ProcessStartInfo]::new(
        (Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell\v1.0\powershell.exe'), $Arguments)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.WorkingDirectory = $Folder
    return [Diagnostics.Process]::Start($start)
}

function Invoke-UpdateWindow([int]$Id) {
    $work = $PSScriptRoot
    $plan = [IO.File]::ReadAllText((Join-Path $work 'plan.json')) | ConvertFrom-Json
    $quiet = $null -ne $plan.PSObject.Properties['ShowWindow'] -and $plan.ShowWindow -eq $false
    $onExit = $null -ne $plan.PSObject.Properties['OnExit'] -and $plan.OnExit -eq $true
    $ui = New-UpdateWindow $plan.Executable
    $state = @{
        Phase = 'Waiting'; Visible = $false; DoneAt = $null; Reopens = !$onExit
        Worker = [Diagnostics.Process]::GetProcessById($Id); Parent = $null
    }
    try { $state.Parent = [Diagnostics.Process]::GetProcessById($plan.ParentId); $null = $state.Parent.Handle } catch { }

    $show = {
        if (!$state.Visible) { $state.Visible = $true; $ui.Window.Show(); $null = $ui.Window.Activate() }
    }
    $finish = { [Windows.Threading.Dispatcher]::CurrentDispatcher.InvokeShutdown() }
    $fail = {
        param($kind)
        $state.Phase = 'Failed'
        $canRetry = $kind -eq 'restored' -and [IO.File]::Exists((Join-Path $work $plan.Package))
        Set-UpdateState $ui 'Failed' $plan.CurrentVersion $kind $canRetry
        & $show
    }
    $timer = [Windows.Threading.DispatcherTimer]::new()
    $timer.Interval = [TimeSpan]::FromMilliseconds(150)
    $timer.Add_Tick({
        try {
            $resultPath = Join-Path $work 'result.json'
            # Sampled first, so a result written just before the worker exits is not missed.
            $workerGone = $state.Worker.HasExited
            $result = if ([IO.File]::Exists($resultPath)) { [IO.File]::ReadAllText($resultPath) | ConvertFrom-Json } else { $null }
            switch ($state.Phase) {
                'Waiting' {
                    $closed = [IO.File]::Exists((Join-Path $work 'commit')) -and ($null -eq $state.Parent -or $state.Parent.HasExited)
                    if ($result -or $closed) {
                        $state.Phase = 'Installing'
                        Set-UpdateState $ui 'Installing' $plan.Version
                        if (!$quiet) { & $show }
                    } elseif ($workerGone) { & $finish }
                }
                'Installing' {
                    if ($result -and $result.State -eq 'failed') { & $fail $result.Kind }
                    elseif ($result) {
                        $state.Phase = 'Done'
                        $state.DoneAt = [DateTime]::UtcNow
                        if (!$state.Visible) { break }
                        Set-UpdateState $ui 'Done' $plan.Version -Reopens $state.Reopens
                    } elseif ($workerGone) {
                        & $fail $(if ([IO.File]::Exists((Join-Path ([IO.Path]::GetDirectoryName($work)) 'pending'))) { 'interrupted' } else { 'restored' })
                    }
                }
                'Done' {
                    # "installed" waits for the worker to see Muninn stay open.
                    if ($result -and $result.State -eq 'failed') { & $fail $result.Kind }
                    elseif (!$state.Visible) { if ($workerGone -or $result.State -eq 'done') { & $finish } }
                    elseif (($workerGone -or $result.State -eq 'done') -and ([DateTime]::UtcNow - $state.DoneAt).TotalSeconds -ge 2.2) { & $finish }
                }
            }
        } catch { }   # A half-written or locked file is read again on the next tick.
    })

    $ui.Close.Add_Click({ $ui.Window.Close() })
    $ui.Window.Add_Closed({ & $finish })
    $ui.Again.Add_Click({
        try {
            [IO.File]::Delete((Join-Path $work 'result.json'))
            # The worker verifies the package and the installation again before running anything.
            $state.Worker = Start-HiddenPowerShell ('-NoProfile -NonInteractive -STA -ExecutionPolicy Bypass -File "{0}" -Retry' -f (Join-Path $work 'install.ps1')) $work
            $state.Parent = $null
            $state.Phase = 'Installing'
            $state.Reopens = $true
            Set-UpdateState $ui 'Installing' $plan.Version
        } catch { $ui.Detail.Text = 'The update could not be started again. ' + $_.Exception.Message }
    })
    $ui.Open.Add_Click({
        try {
            Start-Process -FilePath $plan.Executable -WorkingDirectory ([IO.Path]::GetDirectoryName($plan.Executable))
            $ui.Window.Close()
        } catch { $ui.Detail.Text = 'Muninn could not be opened. Open it from the Start menu.' }
    })
    $ui.ShowLog.Add_Click({
        foreach ($name in 'setup.log', 'error.txt') {
            $log = Join-Path $work $name
            if ([IO.File]::Exists($log)) {
                Start-Process -FilePath (Join-Path ([Environment]::SystemDirectory) 'notepad.exe') -ArgumentList "`"$log`""
                return
            }
        }
        Start-Process -FilePath $work
    })

    # Tells the worker it can keep Setup's own progress window closed.
    [IO.File]::WriteAllText((Join-Path $work 'window-ready'), [string]$PID)
    $timer.Start()
    [Windows.Threading.Dispatcher]::Run()
}

if ($MyInvocation.InvocationName -ne '.') { Invoke-UpdateWindow $WorkerId }
