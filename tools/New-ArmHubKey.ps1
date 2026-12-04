#Requires -Version 7
<#
.SYNOPSIS
產生 ArmHub 服務金鑰（需 PowerShell 7+）。一次為所有連線端產生，並依「要貼到哪裡」分段輸出：
  1. HubCenter：appsettings.json 的 ArmHub 區段（只含雜湊）
  2. ARM 中心（Publisher）：appsettings.json 的 SignalR 區段（或 systemd 環境變數）
  3. 各子系統（Subscriber）：appsettings.json 的 SignalR 區段（或 IIS 站台環境變數）
  4. template 用的假值（可進版控）

子系統的 ArmClientOptions（ARM 網址、Valkey 唯讀連線等）不在此腳本範圍，
請用 HIS2_ARM_V2 repo 的 tools/ArmSecretTool（C# console）。
只為單一系統產生 ArmHub 金鑰時，ArmSecretTool 的 arm / subsystem --generate access-key 也能產生。

.PARAMETER Client
連線端清單，格式 "Name:Role" 或 "Name:Role:SystemId"（省略 SystemId 時同 Name）。
Role 為 Publisher 或 Subscriber。可用逗號或空白分隔。

.PARAMETER ArmHubUrl
ArmHub 網址，會一併寫進輸出的 SignalR 區段。預設 https://hub.his2.internal/armhub。

.PARAMETER IisSiteFormat
子系統在 IIS 的站台路徑格式，{0} 代入 Name。
預設 'Default Web Site/{0}'（掛在預設網站下的應用程式）；獨立站台請用 '{0}'。

.PARAMETER RequireAuthentication
輸出的 HubCenter 設定是否要求驗證。過渡期不加（false）；Hub 已啟用驗證後重新產生金鑰時務必加上。

.PARAMETER OutFile
另存一份 JSON（含明文 Key），供交付使用；交付後請刪除，勿進版控。

.EXAMPLE
pwsh .\tools\New-ArmHubKey.ps1 -Client "HIS2_ARM_V2:Publisher,HIS2_MRA:Subscriber" -ArmHubUrl https://hub.his2.internal/armhub -RequireAuthentication
#>
[CmdletBinding(PositionalBinding = $false)]
param(
    [Parameter(Mandatory, ValueFromRemainingArguments)] [string[]] $Client,
    [string] $ArmHubUrl = 'https://hub.his2.internal/armhub',
    [string] $IisSiteFormat = 'Default Web Site/{0}',
    [switch] $RequireAuthentication,
    [string] $OutFile
)

$ErrorActionPreference = 'Stop'
$roles = 'Publisher', 'Subscriber'

$ArmHubUrl = $ArmHubUrl.Trim()
if (-not [Uri]::IsWellFormedUriString($ArmHubUrl, [UriKind]::Absolute)) {
    throw "ArmHubUrl 不是有效的網址：'$ArmHubUrl'"
}

function Get-SignalRJson([string] $key) {
    [ordered]@{ SignalR = [ordered]@{ ArmHubUrl = $ArmHubUrl; AccessKey = $key } } | ConvertTo-Json
}

if ($OutFile -and [IO.Path]::GetExtension($OutFile) -ne '.json') {
    throw "-OutFile 應為 .json 檔案路徑：'$OutFile'"
}

# pwsh -File 不會把 "a, b" 解析成陣列；ValueFromRemainingArguments 收下多出的引數後，再以逗號拆開
$Client = $Client -split ',' | ForEach-Object Trim | Where-Object { $_ }

$entries = foreach ($spec in $Client) {
    $parts = @($spec.Split(':') | ForEach-Object Trim)
    if ($parts.Count -lt 2 -or $parts.Count -gt 3 -or [string]::IsNullOrWhiteSpace($parts[0])) {
        throw "格式錯誤：'$spec'，應為 Name:Role 或 Name:Role:SystemId"
    }

    $role = $roles | Where-Object { $_ -eq $parts[1] }
    if (-not $role) {
        throw "Role 錯誤：'$($parts[1])'（$spec），只能是 Publisher 或 Subscriber"
    }

    $systemId = if ($parts.Count -eq 3) { $parts[2] } else { $parts[0] }
    if ([string]::IsNullOrWhiteSpace($systemId)) {
        throw "SystemId 不可為空：'$spec'"
    }

    $bytes = [System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32)
    $key = [Convert]::ToBase64String($bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')

    [pscustomobject]@{
        Name     = $parts[0]
        Role     = $role
        SystemId = $systemId.ToUpperInvariant()
        Key      = $key
        KeyHash  = [Convert]::ToHexString(
            [System.Security.Cryptography.SHA256]::HashData([System.Text.Encoding]::UTF8.GetBytes($key)))
    }
}

$duplicates = $entries | Group-Object Name | Where-Object Count -gt 1
if ($duplicates) {
    throw "Name 重複：$($duplicates.Name -join ', ')"
}

$publishers  = @($entries | Where-Object Role -eq 'Publisher')
$subscribers = @($entries | Where-Object Role -eq 'Subscriber')

if ($publishers.Count -eq 0) {
    Write-Warning '沒有任何 Publisher，ARM 中心將無法以金鑰發送通知'
}

# ─────────────────────────────────────────────────────────────
# 1. HubCenter
# ─────────────────────────────────────────────────────────────
$hubConfig = [ordered]@{
    ArmHub = [ordered]@{
        RequireAuthentication = [bool]$RequireAuthentication
        Clients               = @($entries | ForEach-Object {
            [ordered]@{ Name = $_.Name; Role = $_.Role; SystemId = $_.SystemId; KeyHash = $_.KeyHash }
        })
    }
}

Write-Host "`n════ 1. HubCenter：取代 appsettings.json 的 ArmHub 區段（只含雜湊，可進版控）════" -ForegroundColor Cyan
$hubConfig | ConvertTo-Json -Depth 5 | Write-Host
Write-Host '⚠ 這段會取代整個 Clients 清單；未列在本次 -Client 的連線端會失去連線權限。' -ForegroundColor Yellow
if (-not $RequireAuthentication) {
    Write-Host '⚠ RequireAuthentication = false（過渡期設定）。Hub 已改為 true 後重新產生金鑰時，請加 -RequireAuthentication。' -ForegroundColor Yellow
}

# ─────────────────────────────────────────────────────────────
# 2. ARM 中心（Publisher）
# ─────────────────────────────────────────────────────────────
foreach ($e in $publishers) {
    Write-Host "`n════ 2. ARM 中心（Publisher）：$($e.Name)，SystemId=$($e.SystemId) ════" -ForegroundColor Cyan

    Write-Host '擇一：'
    Write-Host '(A) ARM 伺服器上的 appsettings.json（不進版控）：以下列內容取代 SignalR 區段' -ForegroundColor Green
    Get-SignalRJson $e.Key | Write-Host

    Write-Host '(B) Linux systemd：加在 [Service] 區段，然後 systemctl daemon-reload && systemctl restart <服務>' -ForegroundColor Green
    Write-Host "Environment=SignalR__AccessKey=$($e.Key)"
}

# ─────────────────────────────────────────────────────────────
# 3. 子系統（Subscriber）
# ─────────────────────────────────────────────────────────────
foreach ($e in $subscribers) {
    $site = $IisSiteFormat -f $e.Name

    Write-Host "`n════ 3. 子系統（Subscriber）：$($e.Name)，SystemId=$($e.SystemId) ════" -ForegroundColor Cyan
    Write-Host '擇一：'
    Write-Host "(A) $($e.Name) 伺服器上的 appsettings.json（不進版控）：以下列內容取代 SignalR 區段" -ForegroundColor Green
    Get-SignalRJson $e.Key | Write-Host

    Write-Host "(B) IIS 站台環境變數：到 $($e.Name) 的 IIS 主機，以「系統管理員」開啟 PowerShell，整段貼上執行（站台路徑不同請先改 `$site）" -ForegroundColor Green

    @"
Import-Module WebAdministration
`$site   = '$site'
`$psPath = 'MACHINE/WEBROOT/APPHOST'
`$filter = 'system.webServer/aspNetCore/environmentVariables'
Remove-WebConfigurationProperty -PSPath `$psPath -Location `$site -Filter `$filter -Name '.' -AtElement @{ name = 'SignalR__AccessKey' } -ErrorAction SilentlyContinue
Add-WebConfigurationProperty    -PSPath `$psPath -Location `$site -Filter `$filter -Name '.' -Value @{ name = 'SignalR__AccessKey'; value = '$($e.Key)' }
Write-Host "已設定 `$site 的 SignalR__AccessKey" -ForegroundColor Green
"@ | Write-Host
}

# ─────────────────────────────────────────────────────────────
# 4. template 用的假值
# ─────────────────────────────────────────────────────────────
Write-Host "`n════ 4. template 用的假值（可進版控，不含任何金鑰）════" -ForegroundColor Cyan

Write-Host 'HubCenter 的 appsettings.json.template：' -ForegroundColor Green
[ordered]@{
    ArmHub = [ordered]@{
        RequireAuthentication = [bool]$RequireAuthentication
        Clients               = @($entries | ForEach-Object {
            [ordered]@{ Name = $_.Name; Role = $_.Role; SystemId = $_.SystemId; KeyHash = '<64 字元 KeyHash：由 New-ArmHubKey.ps1 第 1 段產生>' }
        })
    }
} | ConvertTo-Json -Depth 5 | Write-Host
Write-Host '（HubCenter 啟動時會檢查 KeyHash 格式，忘了替換假值會直接啟動失敗，不會悄悄以錯誤設定運作）' -ForegroundColor DarkGray

foreach ($e in $entries) {
    $label = if ($e.Role -eq 'Publisher') { 'ARM（Publisher）' } else { "$($e.Name)（Subscriber）" }
    $section = if ($e.Role -eq 'Publisher') { 2 } else { 3 }
    Write-Host "`n$label 的 appsettings.json.template：" -ForegroundColor Green
    Get-SignalRJson "<ArmHub 服務金鑰：New-ArmHubKey.ps1 第 $section 段 $($e.Name) 的 Key>" | Write-Host
}
Write-Host '（SDK 偵測到含 < > 的假值會視為未設定並記錄 Error，不會拿假值連線）' -ForegroundColor DarkGray

if ($OutFile) {
    $entries | Select-Object Name, Role, SystemId, Key |
        ConvertTo-Json -AsArray | Set-Content -Path $OutFile -Encoding utf8
    Write-Host "`n已另存 Key 清單：$OutFile（交付後請刪除，勿進版控）" -ForegroundColor Yellow
}

Write-Host "`n════ 完成後確認 ════" -ForegroundColor Cyan
Write-Host '- HubCenter 啟動 log：「ArmHub 驗證設定：... 已登錄 N 個連線端」'
Write-Host '- ARM log：「ARM Notification Service 已連線至 ArmHub」，且沒有「SignalR:AccessKey 未設定」的 Warning'
Write-Host '- 各子系統 log：「ArmNotificationObserver 已連線至 ArmHub」→「已加入 Group sys:<SystemId>」'
Write-Host '- 出現「ArmHub 拒絕連線（401）」代表該端金鑰與 HubCenter 登錄的雜湊不符'
