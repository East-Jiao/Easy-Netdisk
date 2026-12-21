# Run with PowerShell 7. Keep the signing identity outside source control.
[CmdletBinding()]
param(
    [string]$Sdk = $env:ANDROID_HOME,
    [string]$Jdk = $env:JAVA_HOME,
    [string]$BuildTools = '37.0.0',
    [switch]$CreateKey
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$key = Join-Path $root 'work\private\android-release.jks'
$pass = Join-Path $root 'work\private\android-sign.pass'
$tools = Join-Path $Sdk "build-tools\$BuildTools"
$unsigned = Join-Path $root 'work\mobile\cn.hydranemo.easynetdisk.apk'
$aligned = Join-Path $root 'work\mobile\aligned.apk'
$signed = Join-Path $root 'work\mobile\verified.apk'
$oldJava = $env:JAVA_HOME
$oldPass = $env:EASY_APK_PASS
try {
    $env:JAVA_HOME = $Jdk
    if ($CreateKey) {
        if ((Test-Path $key) -or (Test-Path $pass)) { throw 'Existing identity found; omit -CreateKey.' }
        $null = New-Item -ItemType Directory -Path (Split-Path $key) -Force
        $env:EASY_APK_PASS = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
        Set-Content -LiteralPath $pass -Encoding ascii -NoNewline -Value $env:EASY_APK_PASS
        & "$Jdk\bin\keytool.exe" -genkeypair -alias easynetdisk -keyalg RSA -keysize 3072 -validity 10000 -keystore $key -storepass:env EASY_APK_PASS -keypass:env EASY_APK_PASS -dname "CN=EasyNetdisk, O=EasyNetdisk, C=CN" -storetype PKCS12
    }
    $env:EASY_APK_PASS = (Get-Content -LiteralPath $pass -Raw).Trim()
    & "$tools\zipalign.exe" -P 16 -f 4 $unsigned $aligned
    & "$tools\apksigner.bat" sign --ks $key --ks-key-alias easynetdisk --ks-pass env:EASY_APK_PASS --key-pass env:EASY_APK_PASS --out $signed $aligned
    & "$tools\apksigner.bat" verify --verbose --print-certs $signed
    & "$tools\zipalign.exe" -c -P 16 4 $signed
    & "$tools\aapt.exe" dump badging $signed | Select-String 'sdkVersion|native-code|package: name|launchable-activity'
    $null = New-Item -ItemType Directory -Path "$root\Release" -Force
    Copy-Item -LiteralPath $signed -Destination "$root\Release\EasyNetdisk.apk" -Force
} finally {
    $env:EASY_APK_PASS = $oldPass
    $env:JAVA_HOME = $oldJava
}
