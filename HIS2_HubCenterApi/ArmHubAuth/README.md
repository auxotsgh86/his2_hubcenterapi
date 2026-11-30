# ArmHub（/armhub）

HIS2 ARM V2 權限快取失效通知專用的 SignalR Hub，以服務金鑰驗證連線端並控管發送與 Group 權限。
專案整體說明、建置與測試請見 [repo 根目錄 README](../../README.md)。

> 文件中的指令皆在 repo 根目錄執行。

---

## 目錄

- [相關檔案](#相關檔案)
- [新院區部署檢查清單](#新院區部署檢查清單)
- [ArmHub 概念](#armhub-概念)
- [ArmHub 設定](#armhub-設定)
- [啟動檢查與狀態 log](#啟動檢查與狀態-log)
- [產生金鑰](#產生金鑰)
- [用戶端連線範例](#用戶端連線範例)
- [Hub 方法與權限](#hub-方法與權限)
- [上線步驟](#上線步驟)
- [換發金鑰](#換發金鑰)
- [Log 與安全注意事項](#log-與安全注意事項)
- [疑難排解](#疑難排解)
- [測試涵蓋範圍](#測試涵蓋範圍)
- [日後擴充：瀏覽器使用者 JWT](#日後擴充瀏覽器使用者-jwt)

---

## 相關檔案

```
his2_hubcenterapi/
├─ HIS2_HubCenterApi/
│  ├─ Program.cs                      # 驗證、policy 註冊與 /armhub 對應
│  ├─ appsettings.json.template       # ArmHub 設定範本（假值）
│  ├─ ArmHubAuth/
│  │  ├─ ArmHubAuthDefaults.cs        # scheme / policy / claim 名稱常數
│  │  ├─ ArmHubOptions.cs             # ArmHub 設定類別與檢查
│  │  ├─ ArmHubKeyAuthenticationHandler.cs  # 服務金鑰驗證
│  │  ├─ ArmHubConnectRequirement.cs  # 連線授權規則（含漸進上線）
│  │  └─ ArmHubStartupLog.cs          # 啟動時記錄 ArmHub 驗證狀態
│  └─ Publib/ArmHubLib.cs             # /armhub
├─ HIS2_HubCenterApi.Tests/           # ArmHub 整合測試
└─ tools/New-ArmHubKey.ps1            # 產生服務金鑰與雜湊
```

---

## 新院區部署檢查清單

每個院區都要**自行產生金鑰**，不可沿用其他院區的設定檔。依序完成：

- [ ] 1. 列出這個院區要接 ArmHub 的連線端：ARM 中心（Publisher）與每個子系統（Subscriber）的 SystemId。
- [ ] 2. 執行金鑰工具，一次產生全部（見[產生金鑰](#產生金鑰)）：
  ```powershell
  .\tools\New-ArmHubKey.ps1 -Client ARM:Publisher:HIS2_ARM_V2, HIS2_MRA:Subscriber, HIS2_OPD:Subscriber
  ```
- [ ] 3. 把輸出的「1. 貼入 HubCenter」區段貼進 HubCenter 的 `appsettings.json`（保持 `RequireAuthentication: false`）。
- [ ] 4. 把「2. 交給各連線端的 Key」依系統分別填入 ARM 與各子系統的設定。請以安全管道交付，不要進版控。
- [ ] 5. 部署 HubCenter，確認啟動 log 出現：
  ```
  ArmHub 驗證設定：RequireAuthentication=False，已登錄 3 個連線端：ARM(Publisher, HIS2_ARM_V2), ...
  ```
  若出現「尚未登錄任何連線端金鑰」或「未登錄任何 Publisher」，回到步驟 3。
- [ ] 6. 部署 ARM 與各子系統，觀察 HubCenter log **沒有**「金鑰驗證失敗」、「匿名連線」、「匿名呼叫」。
- [ ] 7. 將 `RequireAuthentication` 改為 `true`，再確認一次各系統能收到通知。
- [ ] 8. 刪除工具另存的 Key 檔（若有用 `-OutFile`）。

> 漏掉步驟 3 就把 `RequireAuthentication` 設為 `true`，HubCenter 會直接啟動失敗並提示執行金鑰工具，不會帶著錯誤設定上線。

---

## ArmHub 概念

```mermaid
sequenceDiagram
    participant ARM as ARM 中心<br/>(Publisher)
    participant Hub as HubCenter /armhub
    participant MRA as 子系統 HIS2_MRA<br/>(Subscriber)

    MRA->>Hub: 連線（Bearer 金鑰）
    Hub-->>MRA: 驗證通過，arm:role=Subscriber, arm:system=HIS2_MRA
    MRA->>Hub: JoinSystemGroup("HIS2_MRA")
    ARM->>Hub: 連線（Bearer 金鑰）
    ARM->>Hub: SendToAll("PermissionCacheInvalidated", { UserIds })
    Hub-->>MRA: PermissionCacheInvalidated
    MRA->>MRA: 清除本機權限快取
```

- **每個連線端一把服務金鑰**。HubCenter 只存金鑰的 SHA-256 雜湊（`KeyHash`），不存明文。
- 驗證成功後連線帶有兩個 claim：
  - `arm:role`：`Publisher`（ARM 中心）或 `Subscriber`（各子系統）
  - `arm:system`：該連線端的 SystemId
- 驗證只套用在 `/armhub`（policy `ArmHub.Connect`），不是整個應用程式的預設 scheme。

### 金鑰放在哪裡

| 位置 | 內容 | 外洩影響 |
|---|---|---|
| 子系統 / ARM 的設定 | 明文 **Key** | 可假冒該系統連線，須換發 |
| HubCenter `ArmHub:Clients` | **KeyHash** | 無法反推 Key，不能拿來連線 |

---

## ArmHub 設定

`appsettings.json`（或環境變數、IIS 應用程式設定）：

```json
{
  "ArmHub": {
    "RequireAuthentication": false,
    "Clients": [
      {
        "Name": "ARM",
        "Role": "Publisher",
        "SystemId": "HIS2_ARM_V2",
        "KeyHash": "9F86D081884C7D659A2FEAA0C55AD015A3BF4F1B2B0B822CD15D6C15B0F00A08"
      },
      {
        "Name": "HIS2_MRA",
        "Role": "Subscriber",
        "SystemId": "HIS2_MRA",
        "KeyHash": "60303AE22B998861BCE3B28F33EEC1BE758A213C86C93C076DBE9F558C11C752"
      }
    ]
  }
}
```

> 以上 KeyHash 為示範用假值，請以 `New-ArmHubKey.ps1` 產生實際值。

| 欄位 | 說明 |
|---|---|
| `RequireAuthentication` | `false`：過渡期，匿名連線仍允許但記 Warning。`true`：只接受有效金鑰。可熱更新，不需重啟 |
| `Clients[].Name` | 連線端名稱，用於 log |
| `Clients[].Role` | `Publisher` 或 `Subscriber`（大小寫須一致） |
| `Clients[].SystemId` | 須與子系統的 `ArmClientOptions.SystemId` 相同，決定可加入的 Group |
| `Clients[].KeyHash` | 金鑰 UTF-8 位元組的 SHA-256，64 字元 hex（大小寫皆可） |

啟動時會檢查設定；任何一筆欄位缺漏或格式錯誤，**HubCenter 會啟動失敗**，錯誤訊息為：

```
ArmHub:Clients 設定錯誤：Name、SystemId 必填，Role 須為 Publisher/Subscriber，KeyHash 須為 64 字元 hex
```

以環境變數設定時，用雙底線表示階層，例如：

```powershell
$env:ArmHub__RequireAuthentication = "true"
$env:ArmHub__Clients__0__Name      = "ARM"
$env:ArmHub__Clients__0__Role      = "Publisher"
$env:ArmHub__Clients__0__SystemId  = "HIS2_ARM_V2"
$env:ArmHub__Clients__0__KeyHash   = "<KeyHash>"
```

---

## 啟動檢查與狀態 log

HubCenter 啟動時會檢查 ArmHub 設定，並把狀態寫進 log（category `HIS2_HubCenterApi.ArmHub`，不含 KeyHash）。

**啟動失敗**（程序直接結束）：

| 訊息 | 原因 |
|---|---|
| `ArmHub:Clients 設定錯誤：...` | 某筆 Clients 欄位缺漏或格式錯誤 |
| `ArmHub:RequireAuthentication=true 但 ArmHub:Clients 為空，...請先以 tools/New-ArmHubKey.ps1 產生金鑰並登錄` | 強制驗證但沒有登錄任何金鑰，所有連線都會被拒 |

**啟動 log**：

| 等級 | 訊息 | 意義 |
|---|---|---|
| Information | `ArmHub 驗證設定：RequireAuthentication=...，已登錄 N 個連線端：ARM(Publisher, HIS2_ARM_V2), ...` | 正常，對照是否與預期一致 |
| Warning | `ArmHub 尚未登錄任何連線端金鑰...` | 忘了產生或貼上金鑰；目前全部是匿名連線 |
| Warning | `ArmHub 未登錄任何 Publisher...` | ARM 中心帶金鑰連線會被拒，無法發送通知 |
| Warning | `ArmHub 未強制驗證（RequireAuthentication=false）...` | 過渡期提醒；全部連線端帶金鑰後應改為 `true` |

---

## 產生金鑰

需 PowerShell 7 以上（`pwsh`）。在 pwsh 中執行，一次列出所有連線端：

```powershell
.\tools\New-ArmHubKey.ps1 -Client ARM:Publisher:HIS2_ARM_V2, HIS2_MRA:Subscriber, HIS2_OPD:Subscriber
```

- 格式：`Name:Role` 或 `Name:Role:SystemId`，省略 SystemId 時等於 Name。
- Role 只能是 `Publisher` 或 `Subscriber`（大小寫不拘，輸出時會正規化）。
- 也可以寫成一個字串：`-Client "ARM:Publisher:HIS2_ARM_V2,HIS2_MRA:Subscriber"`。
- 加 `-OutFile keys.json` 會另存一份含明文 Key 的清單，交付後請刪除。
- 格式錯誤、Role 錯誤、Name 重複會直接報錯；沒有任何 Publisher 會警告。

輸出範例（Key 與 KeyHash 每次皆不同）：

```
=== 1. 貼入 HubCenter appsettings.json（只含 KeyHash）===
{
  "ArmHub": {
    "RequireAuthentication": false,
    "Clients": [
      { "Name": "ARM", "Role": "Publisher", "SystemId": "HIS2_ARM_V2", "KeyHash": "9F86D0..." },
      { "Name": "HIS2_MRA", "Role": "Subscriber", "SystemId": "HIS2_MRA", "KeyHash": "60303A..." }
    ]
  }
}

=== 2. 交給各連線端的 Key（明文，請以安全管道交付）===
Name     SystemId    Role       Key
----     --------    ----       ---
ARM      HIS2_ARM_V2 Publisher  q3Vh0x7cJ2...（43 字元）
HIS2_MRA HIS2_MRA    Subscriber Zp81LmQe4a...
```

- **區段 1** → 貼進 HubCenter 設定（只有 KeyHash）
- **區段 2** → 每個 Key 只交給對應的系統，放進它的設定（不要進版控）

每個連線端各一把，不要共用。

### 自行驗算 KeyHash

```powershell
$key = "<Key>"
[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($key)))
```

---

## 用戶端連線範例

金鑰以 SignalR 標準方式帶入：.NET 用戶端設定 `AccessTokenProvider`，negotiate 會帶 `Authorization: Bearer <Key>`。
瀏覽器 WebSocket 無法設定 header，會改用 `access_token` 查詢字串；HubCenter 兩種都支援。

正式環境 ArmHub 位址：`https://his2hub01.ndmctsgh.edu.tw:448/armhub`。金鑰隨請求傳送，請一律使用 https。

### ARM 中心（Publisher）

設定（`ArmHubKey` 為示範用的屬性名稱，依實際 options 類別命名）：

```json
{
  "SignalR": {
    "ArmHubUrl": "https://his2hub01.ndmctsgh.edu.tw:448/armhub",
    "ArmHubKey": "<ARM 的 Key>"
  }
}
```

建立連線：

```csharp
_hubConnection = new HubConnectionBuilder()
    .WithUrl(_options.ArmHubUrl, options =>
    {
        options.AccessTokenProvider = () => Task.FromResult<string?>(_options.ArmHubKey);
    })
    .WithAutomaticReconnect()
    .Build();
```

發送權限失效通知：

```csharp
// 全部子系統
await _hubConnection.InvokeAsync(
    "SendToAll",
    "PermissionCacheInvalidated",
    new { UserIds = new[] { "A001", "A002" } },
    cancellationToken);

// 只送給 HIS2_MRA
await _hubConnection.InvokeAsync(
    "SendToGroup",
    "sys:HIS2_MRA",
    "PermissionCacheInvalidated",
    new { UserIds = new[] { "A001" } },
    cancellationToken);
```

### 子系統（Subscriber）

設定：

```json
{
  "SignalR": {
    "ArmHubUrl": "https://his2hub01.ndmctsgh.edu.tw:448/armhub",
    "ArmHubKey": "<HIS2_MRA 的 Key>"
  },
  "ArmClient": {
    "SystemId": "HIS2_MRA"
  }
}
```

建立連線、加入 Group、接收事件：

```csharp
_connection = new HubConnectionBuilder()
    .WithUrl(_signalROptions.ArmHubUrl, options =>
    {
        options.AccessTokenProvider = () => Task.FromResult<string?>(_signalROptions.ArmHubKey);
    })
    .WithAutomaticReconnect()
    .Build();

_connection.On<PermissionCacheInvalidatedEvent>(
    "PermissionCacheInvalidated",
    evt => { /* 清除 evt.UserIds 的本機快取 */ });

// 重新連線後 Group 成員資格會消失，需重新加入
_connection.Reconnected += async _ =>
    await _connection.InvokeAsync("JoinSystemGroup", _armOptions.SystemId);

await _connection.StartAsync(cancellationToken);
await _connection.InvokeAsync("JoinSystemGroup", _armOptions.SystemId, cancellationToken);
```

```csharp
public sealed record PermissionCacheInvalidatedEvent(string[] UserIds);
```

> `JoinSystemGroup` 的參數必須等於 HubCenter 設定中該金鑰的 `SystemId`（不分大小寫），否則會丟出 `HubException`。
> 實際加入的 Group 一律以 HubCenter 設定的 `SystemId` 組成（SignalR Group 名稱分大小寫），因此 ARM 的 `SendToGroup` 也必須使用設定中的寫法。

### 以 HTTP 快速檢查金鑰是否有效

```powershell
# 200 = 金鑰有效；401 = 金鑰無效（或 RequireAuthentication=true 時未帶金鑰）
Invoke-WebRequest -Method Post `
  -Uri "https://his2hub01.ndmctsgh.edu.tw:448/armhub/negotiate?negotiateVersion=1" `
  -Headers @{ Authorization = "Bearer <Key>" } |
  Select-Object StatusCode
```

---

## Hub 方法與權限

| 方法 | 已驗證 Publisher | 已驗證 Subscriber | 匿名（`RequireAuthentication=false`） | 匿名（`true`） |
|---|---|---|---|---|
| `SendToAll(eventName, payload)` | 允許 | `HubException` | 允許，記 Warning | 拒絕連線 |
| `SendToGroup(groupName, eventName, payload)` | 允許 | `HubException` | 允許，記 Warning | 拒絕連線 |
| `JoinSystemGroup(systemId)` | 僅限自己的 SystemId | 僅限自己的 SystemId | 允許，記 Warning | 拒絕連線 |
| `LeaveSystemGroup(systemId)` | 僅限自己的 SystemId | 僅限自己的 SystemId | 允許，記 Warning | 拒絕連線 |

連線階段：

| 情況 | `RequireAuthentication=false` | `RequireAuthentication=true` |
|---|---|---|
| 有效金鑰 | 允許 | 允許 |
| 錯誤金鑰 | **401 拒絕** | 401 拒絕 |
| 未帶金鑰 | 允許，記 Warning | 401 拒絕 |

Group 命名慣例：`sys:{SystemId}`，例如 `sys:HIS2_MRA`。

若連線建立後才把 `RequireAuthentication` 改為 `true`，既有匿名連線的後續呼叫會收到 `HubException("未驗證的連線")`。

---

## 上線步驟

1. **發金鑰**：以 `New-ArmHubKey.ps1` 為 ARM 與每個子系統產生金鑰，將輸出的 `ArmHub` 區段貼入 HubCenter，
   保持 `RequireAuthentication: false`，部署 HubCenter 並確認啟動 log 列出的連線端正確。
2. **更新用戶端**（HIS2_ARM_KEYDB）：`ArmNotificationService` 與 `ArmNotificationObserver` 加上 `AccessTokenProvider`，
   金鑰由各自設定讀取；部署 ARM 與各子系統。
3. **觀察 log**：確認 HubCenter 已沒有下列 Warning：
   - `ArmHub 匿名連線（過渡期允許）`
   - `ArmHub 匿名呼叫 ...（過渡期允許）`
   - `ArmHub 金鑰驗證失敗`
4. **啟用強制驗證**：將 `RequireAuthentication` 改為 `true`（熱更新，不需重啟）。

回復方式：將 `RequireAuthentication` 改回 `false` 即可恢復允許匿名。

---

## 換發金鑰

不中斷服務的換發流程：

1. 產生新金鑰：`.\tools\New-ArmHubKey.ps1 -Client HIS2_MRA-new:Subscriber:HIS2_MRA`。
2. 在 HubCenter 的 `Clients` **新增**一筆（同 Name / Role / SystemId，新 KeyHash），新舊並存。
3. 更新該子系統的 Key 並重啟。
4. 確認以新金鑰連線成功後，刪除舊的那筆。

```json
"Clients": [
  { "Name": "HIS2_MRA",     "Role": "Subscriber", "SystemId": "HIS2_MRA", "KeyHash": "<舊 KeyHash>" },
  { "Name": "HIS2_MRA-new", "Role": "Subscriber", "SystemId": "HIS2_MRA", "KeyHash": "<新 KeyHash>" }
]
```

---

## Log 與安全注意事項

- 金鑰與 `access_token` 不會寫入應用程式 log；驗證失敗、權限不足只記連線端名稱、IP 與 ConnectionId。
- `Logging:LogLevel:Microsoft.AspNetCore` 請保持 `Warning`。調為 `Information` 時，ASP.NET Core Hosting 會記錄完整請求 URL，
  若用戶端使用 `access_token` 查詢字串，金鑰會進入 log。
- IIS / 反向代理的存取 log 預設會記錄查詢字串；若有用戶端走查詢字串，請設定遮蔽或排除 `access_token`。
  .NET 用戶端（非瀏覽器）以 header 帶金鑰，不受此影響。
- 明文 Key 不要提交到版控；建議使用不進版控的 `appsettings.json`、環境變數或 IIS 應用程式設定。
- `Program.cs` 開頭的 `SuppressAutoDefaultScheme` 開關**不可移除**：.NET 7 起只註冊一個驗證 scheme 時會自動成為預設，
  `ArmHubKey` 將套用到 `/notifyhub`、`/syshub` 等所有請求（有測試會抓到）。

---

## 疑難排解

| 症狀 | 可能原因 | 處理 |
|---|---|---|
| HubCenter 啟動失敗，訊息含 `ArmHub:Clients 設定錯誤` | 某筆 Clients 欄位缺漏、Role 拼錯、KeyHash 不是 64 字元 hex、或把 Clients 寫成字串陣列 | 檢查每一筆皆為完整物件 |
| HubCenter 啟動失敗，訊息含 `RequireAuthentication=true 但 ArmHub:Clients 為空` | 強制驗證但尚未登錄金鑰 | 執行 `New-ArmHubKey.ps1` 並貼上輸出；或先改回 `false` |
| 啟動 log 出現「尚未登錄任何連線端金鑰」 | 部署時漏了登錄金鑰 | 同上 |
| `New-ArmHubKey.ps1` 報 `#Requires` 或找不到 `RandomNumberGenerator.GetBytes` | 用 Windows PowerShell 5.1 執行 | 改用 `pwsh`（PowerShell 7） |
| 用戶端 `StartAsync` 拋出 `HttpRequestException`（401） | 金鑰錯誤；或 `RequireAuthentication=true` 但未帶金鑰 | 以上方 `negotiate` 指令檢查金鑰；查 HubCenter 是否有 `金鑰驗證失敗` |
| `SendToAll` 拋出 `HubException: 權限不足：僅 Publisher 可呼叫` | 使用的是 Subscriber 金鑰 | ARM 中心改用 Role=Publisher 的金鑰 |
| `JoinSystemGroup` 拋出 `HubException: 權限不足：只能操作本身系統的 Group` | 子系統的 SystemId 與 HubCenter 設定的 SystemId 不一致 | 兩邊改為相同 |
| 子系統收不到 `SendToGroup` | 未呼叫 `JoinSystemGroup`，或重連後沒有重新加入 | 在 `Reconnected` 事件重新加入 |

---

## 測試涵蓋範圍

`HIS2_HubCenterApi.Tests` 會在隨機 port 啟動真正的 HubCenter 程序，以 SignalR 用戶端實際連線
（執行方式見根目錄 README）。涵蓋：

- 未帶金鑰且 `RequireAuthentication=true` → 拒絕連線
- 帶錯金鑰（即使 `RequireAuthentication=false`）→ 拒絕連線
- 匿名連線在 `RequireAuthentication=false` 時仍可收送，並記 Warning
- Publisher 發送、Subscriber 接收
- Subscriber 呼叫 `SendToAll` / `SendToGroup` → `HubException`
- 加入或離開他系統 Group → `HubException`；SystemId 大小寫不同時仍加入設定中的 Group
- `access_token` 查詢字串可通過驗證
- `/notifyhub`、`/syshub` 不受影響，`ArmHubKey` 不是預設 scheme
- 金鑰與 KeyHash 不會出現在 log
- `RequireAuthentication=true` 且未登錄金鑰 → 啟動失敗
- 啟動 log 列出已登錄的連線端；未登錄任何金鑰時記 Warning

---

## 日後擴充：瀏覽器使用者 JWT

目前結構已預留：

- 新增另一個 scheme（例如 `ArmUserJwt`），**不要**設為預設 scheme。
- 在 `ArmHub.Connect` policy 加入該 scheme：
  ```csharp
  policy.AddAuthenticationSchemes(ArmHubAuthDefaults.KeyScheme, "ArmUserJwt")
  ```
- `ArmHubConnectHandler` 對任何已驗證身分都放行；使用者 JWT 沒有 `arm:role`，因此無法呼叫 `SendToAll` / `SendToGroup`。
- 依使用者推播可用 `Clients.Users(userIds)`，需視情況註冊 `IUserIdProvider`。
- 瀏覽器直連時須調整 CORS（限制允許的來源，並將 `UseCors()` 移到 `UseAuthorization()` 之前）。
