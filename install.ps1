# Installs OCP for this user and starts it at sign-in. Safe to run again.
# Takes the OCP.exe next to this script, or the latest release when there is none (irm ... | iex).
& {
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue' # the progress bar makes downloads very slow
    $dir = "$env:LOCALAPPDATA\Programs\OCP"
    $run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

    [void](New-Item -ItemType Directory -Force $dir)
    $source = "$PSScriptRoot\OCP.exe"
    if (-not $PSScriptRoot -or -not (Test-Path $source)) {
        $source = "$dir\OCP.new.exe"
        Invoke-WebRequest 'https://github.com/Hssn2/OCP/releases/latest/download/OCP.exe' -OutFile $source -UseBasicParsing
    }

    Get-Process OCP -ErrorAction SilentlyContinue | Stop-Process -PassThru | Wait-Process -Timeout 10
    # Windows can keep the old exe locked for a moment after it closes.
    for ($i = 1; ; $i++) {
        try { Copy-Item $source "$dir\OCP.exe" -Force; break }
        catch [IO.IOException] { if ($i -eq 20) { throw }; Start-Sleep -Milliseconds 500 }
    }
    Set-ItemProperty $run -Name OCP -Value "`"$dir\OCP.exe`""

    Start-Process (Get-ItemProperty $run).OCP
    Start-Sleep 2
    "Kayit:    $((Get-ItemProperty $run).OCP)"
    "Calisan:  $((Get-Process OCP).Path)"
}
