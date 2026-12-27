using namespace System.Management.Automation.Host

# Looking up an absent alias must not auto-import PSReadLine over the current reader.
if ((Get-Command -CommandType Alias -ListImported).Name -contains 'PSConsoleHostReadLine') {
    throw 'An existing PSConsoleHostReadLine alias owns the prompt. Use a clean tab.'
}

function Clear-PSychicLabel($view) {
    if (!$view.Label) { return }
    $ui = $view.Screen
    try {
        $region = $view.Region
        $origin = $view.Origin
        $cells = $ui.GetBufferContents($region)
        if ($view.Overlay -and (!$view.Active -or $view.Wrapped)) {
            # A repeated output line is not evidence of a scroll. Check the prompt too.
            $prompt = $ui.GetBufferContents([Rectangle]::new($region.Left, ($view.PromptRow - 1),
                $region.Right, $view.PromptRow))
            if ([PSychic.PanelContent]::PromptMovedUp($prompt, $view.Prompt, $view.PromptWidth)) {
                $above = [Rectangle]::new($region.Left, ($region.Top - 1), $region.Right, ($region.Bottom - 1))
                $cells = $ui.GetBufferContents($above)
                $origin = [Coordinates]::new($above.Left, $above.Top)
            }
        }
        if ([PSychic.PanelContent]::Restore($cells, $view.Painted, $view.Original)) {
            $ui.SetBufferContents($origin, $cells)
        }
    } catch {
        # A resize can invalidate the saved rectangle. Never discard the accepted line.
        $view.Failure = $_.Exception.Message
    } finally {
        $view.Label = $null
    }
}

function Update-PSychicLabel($view) {
    $ui = $view.Screen
    $line, $position, $directory = & $view.Snapshot $ui
    $window = $ui.WindowPosition
    $size = $ui.WindowSize
    $cursor = $ui.CursorPosition
    $row = $cursor.Y + 1
    $available = $window.Y + $size.Height - $row
    $overlay = $available -eq 0
    $view.Wrapped = $position -gt $cursor.X -or $line -match '[\r\n]'
    if ($overlay) {
        # Protect wrapped input and leave one row for the newline on acceptance.
        if ($view.Wrapped -or $line -match '[^\x20-\x7e]') {
            $null = $view.Session.Update('', 0, $directory, 0)
            Clear-PSychicLabel $view
            return
        }
        $row = $cursor.Y - $view.ExtraPromptLines
        $available = $row - $window.Y - 1
    }
    $job = $view.Session.Update($line, $position, $directory, $available)
    if ($job.IsFaulted) { throw 'PSychic could not read this input.' }
    $panel = $view.Session.Panel
    if (!$panel) { Clear-PSychicLabel $view; return }
    if ($overlay) { $row -= [Math]::Min($available, $panel.Height) }
    if ([object]::ReferenceEquals($view.Label, $panel) -and $view.Overlay -eq $overlay -and $view.Origin.Y -eq $row -and
        $view.Origin.X -eq $window.X -and $view.Width -eq $size.Width) {
        return
    }
    Clear-PSychicLabel $view
    if ($available -le 0 -or $size.Width -le 0 -or $row -lt $window.Y) { return }
    $view.Origin = [Coordinates]::new($window.X, $row)
    $view.Overlay = $overlay
    $view.Width = $size.Width
    $right = $window.X + $size.Width - 1
    $bottom = $row + [Math]::Min($available, $panel.Height) - 1
    if ($overlay) {
        $view.PromptRow = $cursor.Y
        $view.PromptWidth = $cursor.X - $position - $window.X
        $view.Prompt = $ui.GetBufferContents([Rectangle]::new($window.X, $cursor.Y, $right, $cursor.Y))
    }
    $view.Original = $ui.GetBufferContents([Rectangle]::new($window.X, $row, $right, $bottom))
    $cells = $panel.Paint($view.Original, $overlay)
    if ($null -eq $cells) { return }
    $view.Region = [Rectangle]::new($window.X, $row, $right, ($row + $cells.GetLength(0) - 1))
    $ui.SetBufferContents($view.Origin, $cells)
    $view.Painted = $cells
    $view.Label = $panel
}

function Start-PSychicPreview($screen, $snapshot, $extraPromptLines = 0) {
    # PSReadLine 2.4.5 pumps the runspace event queue after a 300 ms key wait.
    $timer = [Timers.Timer]::new(300)
    $timer.AutoReset = $false
    $view = @{
        Screen = $screen
        ExtraPromptLines = $extraPromptLines
        Overlay = $false
        Session = [PSychic.PreviewSession]::new()
        Snapshot = $snapshot
        Update = { param($state) Update-PSychicLabel $state }
        Timer = $timer
        Active = $true
    }
    $action = {
        $v = $Event.MessageData
        if (!$v.Active) { return }
        try {
            & $v.Update $v
        } catch {
            $v.Failure = $_.Exception.Message
            Clear-PSychicLabel $v
            return
        }
        if ($v.Active) { $v.Timer.Start() }
    }
    $view.Subscription = $ExecutionContext.Events.SubscribeEvent(
        $timer, 'Elapsed', "PSychic.$([guid]::NewGuid())", $view, $action, $true, $false)
    $timer.Start()
    return $view
}

function Stop-PSychicPreview($view) {
    $view.Active = $false
    $view.Session.Dispose()
    $view.Timer.Dispose()
    $ExecutionContext.Events.UnsubscribeEvent($view.Subscription)
    Clear-PSychicLabel $view
    if ($view.Failure) { Write-Verbose "PSychic preview unavailable: $($view.Failure)" }
}

function Read-PSychicLine {
    [System.Diagnostics.DebuggerHidden()]
    param()
    $lastRunStatus = $?
    Microsoft.PowerShell.Core\Set-StrictMode -Off
    $options = [Microsoft.PowerShell.PSConsoleReadLine]::GetOptions()
    $view = Start-PSychicPreview $Host.UI.RawUI {
        $line = ''
        $cursor = 0
        [Microsoft.PowerShell.PSConsoleReadLine]::GetBufferState([ref]$line, [ref]$cursor)
        if ($PWD.Provider.Name -ne 'FileSystem') { return '', 0, '' }
        $line, $cursor, $PWD.ProviderPath
    } $options.ExtraPromptLineCount
    try {
        [Microsoft.PowerShell.PSConsoleReadLine]::ReadLine($Host.Runspace, $ExecutionContext, $lastRunStatus)
    } finally {
        Stop-PSychicPreview $view
    }
}

Set-Alias -Name PSConsoleHostReadLine -Value Read-PSychicLine
Export-ModuleMember -Function Read-PSychicLine -Alias PSConsoleHostReadLine
