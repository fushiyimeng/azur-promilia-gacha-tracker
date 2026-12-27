Add-Type -AssemblyName System.Windows.Forms
$message = @"
运行本程序需要 .NET 10 Desktop Runtime（x64）。

Windows 默认只自带 .NET Framework 4.x，不包含 .NET 10。
点击「是」打开微软官方下载页；安装 .NET 10 Desktop Runtime (x64) 后，再次双击 Start.cmd 即可。
"@
$answer = [System.Windows.Forms.MessageBox]::Show($message, '需要 .NET 10 Desktop Runtime', [System.Windows.Forms.MessageBoxButtons]::YesNo, [System.Windows.Forms.MessageBoxIcon]::Warning)
if ($answer -eq [System.Windows.Forms.DialogResult]::Yes) {
    Start-Process 'https://dotnet.microsoft.com/download/dotnet/10.0'
}
