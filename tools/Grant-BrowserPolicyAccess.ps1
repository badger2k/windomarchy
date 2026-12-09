# Grant-BrowserPolicyAccess.ps1 - run ONCE elevated (the installer does this with a UAC prompt).
#
# Chromium-based browsers read their theme colour from the BrowserThemeColor policy, like Omarchy
# does on Linux. Windows only lets administrators write policy keys, even the per-user ones under
# HKCU\Software\Policies. This creates the per-user policy keys of the supported browsers and gives
# the given user write access to exactly these keys, so the theme switcher can run without admin.
#
#   powershell -ExecutionPolicy Bypass -File Grant-BrowserPolicyAccess.ps1 -Sid S-1-5-21-...
param([Parameter(Mandatory = $true)][string]$Sid)
$ErrorActionPreference = 'Stop'

# vendor policy keys: Chrome, Brave + Brave Origin (shared key), Chromium builds (Helium reads this
# too), Helium's own branding
$keys = 'Google\Chrome', 'BraveSoftware\Brave', 'Chromium', 'imput\Helium'

$account = (New-Object System.Security.Principal.SecurityIdentifier $Sid)
$users = [Microsoft.Win32.Registry]::Users
foreach ($k in $keys) {
    $path = "$Sid\Software\Policies\$k"
    $key = $users.CreateSubKey($path)
    $acl = $key.GetAccessControl()
    $rule = New-Object System.Security.AccessControl.RegistryAccessRule($account, 'FullControl',
        'ContainerInherit', 'None', 'Allow')
    $acl.AddAccessRule($rule)
    $key.SetAccessControl($acl)
    $key.Close()
    Write-Host "  write access granted: HKCU\Software\Policies\$k"
}
