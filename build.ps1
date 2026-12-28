$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$winmd = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\UnionMetadata\10.*\Windows.winmd" | Select-Object -Last 1
if (-not $winmd) { throw 'Windows 10/11 SDK gerekli (Windows.winmd bulunamadi).' }
& "$fw\csc.exe" /nologo /codepage:65001 /target:winexe /out:"$PSScriptRoot\OCP.exe" `
    /r:"$fw\System.Runtime.dll" /r:"$fw\System.Runtime.InteropServices.WindowsRuntime.dll" `
    /r:"$fw\System.Runtime.WindowsRuntime.dll" /r:"$($winmd.FullName)" `
    /r:"$fw\System.Management.dll" /r:"$fw\System.Security.dll" /r:"$fw\Accessibility.dll" /r:"$fw\WPF\UIAutomationClient.dll" /r:"$fw\WPF\UIAutomationTypes.dll" /r:"$fw\System.Xaml.dll" /r:"$fw\WPF\WindowsBase.dll" /r:"$fw\WPF\PresentationCore.dll" /r:"$fw\WPF\PresentationFramework.dll" `
    /win32icon:"$PSScriptRoot\OCP.ico" /resource:"$PSScriptRoot\OCP.ico,OCP.ico" /resource:"$PSScriptRoot\Popup.xaml,Popup.xaml" /resource:"$PSScriptRoot\Settings.xaml,Settings.xaml" /resource:"$PSScriptRoot\Languages.txt,Languages.txt" "$PSScriptRoot\*.cs"
exit $LASTEXITCODE
