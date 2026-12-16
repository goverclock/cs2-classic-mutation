$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
[Windows.Forms.Application]::EnableVisualStyles()
$panel=New-Object Windows.Forms.Form
$panel.Text='CS2 经典变异  |  本地服务器'
$panel.StartPosition='CenterScreen'
$panel.ClientSize=New-Object Drawing.Size(660,230)
$panel.Font=New-Object Drawing.Font('Microsoft YaHei UI',10)
$panel.FormBorderStyle='FixedSingle'
$panel.MaximizeBox=$false
function Add-Control($kind,$caption,$x,$y,$w,$h) {
    $c=New-Object "Windows.Forms.$kind"
    $c.Text=$caption
    $c.SetBounds($x,$y,$w,$h)
    $panel.Controls.Add($c)
    return $c
}
$status=Add-Control Label '正在启动 Dust II 服务器，请稍候…' 22 18 620 32
$hint=Add-Control Label '游戏可以保持打开。启动完成后，下方会显示本次连接指令。' 22 55 620 32
$box=Add-Control TextBox '' 22 94 616 34
$box.ReadOnly=$true
$box.Font=New-Object Drawing.Font('Consolas',11)
$copy=Add-Control Button '复制连接指令' 22 146 180 42
$copy.Enabled=$false
$stop=Add-Control Button '停止服务器' 478 146 160 42
$stop.Enabled=$false
$note=Add-Control Label '游戏中按 ~ 打开控制台，粘贴整行指令后回车。' 22 197 610 29
$server=$null
$phase='starting'
$copy.Add_Click({
    try { [Windows.Forms.Clipboard]::SetText($box.Text); $copy.Text='已复制' }
    catch { $box.Focus(); $box.SelectAll(); $note.Text='请按 Ctrl+C 复制选中的指令。' }
})
$stop.Add_Click({$panel.Close()})
$panel.Add_FormClosing({
    if ($script:phase -eq 'starting') { $_.Cancel=$true; return }
    if ($server -and !$server.HasExited) {
        if ([Windows.Forms.MessageBox]::Show('关闭窗口会停止本地服务器，确定要停止吗？','经典变异','YesNo','Question') -ne 'Yes') { $_.Cancel=$true; return }
        $server.Kill()
    }
})
$timer=New-Object Windows.Forms.Timer
$timer.Interval=1000
$timer.Add_Tick({
    if ($server.HasExited) {
        $timer.Stop()
        $status.Text='服务器已停止'
        $hint.Text='请关闭此窗口，再双击桌面快捷方式开服。'
        $copy.Enabled=$false
        $box.Clear()
        $stop.Text='关闭'
    }
})
$panel.Add_Shown({
    $panel.Refresh()
    try {
        . "$PSScriptRoot\Play.ps1" -ServerOnly
        $script:server=$server
        $box.Text="password $sessionKey; connect 127.0.0.1:27025"
        $status.Text='服务器已启动    ·    Dust II    ·    经典变异'
        $hint.Text='点击下方按钮复制指令，切回已打开的 CS2 即可连接。'
        $copy.Enabled=$true
        $script:phase='ready'
        $timer.Start()
        $panel.Activate()
    } catch {
        $script:server=$server
        $script:phase='error'
        $status.Text='服务器启动失败'
        $hint.Text='若已开服，请使用原来的服务器窗口。否则请检查下方错误信息。'
        $box.Text=$_.Exception.Message
        $stop.Text='关闭'
    }
    $stop.Enabled=$true
})
[Windows.Forms.Application]::Run($panel)
