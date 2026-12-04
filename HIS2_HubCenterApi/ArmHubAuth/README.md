# ArmHub（/armhub）手把手教程

ArmHub 是 HubCenter 裡專門給 **HIS2 ARM V2 發送「權限快取失效」通知**用的 SignalR Hub。
ARM 中心改了某些使用者的權限後，透過 ArmHub 通知各子系統（例如 HIS2_MRA）清掉這些使用者的本機權限快取。

為了避免任何人都能連上來假冒 ARM 發通知，ArmHub 用**服務金鑰**驗證每個連線端。
這份教程會一步一步帶你把一個院區的 ArmHub 從「沒有金鑰」設定到「強制驗證」。

> - 專案整體說明、建置與測試請見 [repo 根目錄 README](../../README.md)。
> - 文件中的指令，除非特別註明，都在 **repo 根目錄**執行。
> - 第一次設定一個院區，約需 30–60 分鐘（大部分時間在部署與觀察 log）。

---

## 目錄

**教程**

- [第 0 章：開始前先懂三件事](#第-0-章開始前先懂三件事)
- [第 1 章：準備工作](#第-1-章準備工作)
- [新院區部署檢查清單](#新院區部署檢查清單)
- [步驟 1：列出這個院區的連線端](#步驟-1列出這個院區的連線端)
- [步驟 2：產生金鑰](#步驟-2產生金鑰)
- [步驟 3：把雜湊登錄到 HubCenter](#步驟-3把雜湊登錄到-hubcenter)
- [步驟 4：把金鑰交給 ARM 中心](#步驟-4把金鑰交給-arm-中心)
- [步驟 5：把金鑰交給各子系統](#步驟-5把金鑰交給各子系統)
- [步驟 6：確認每個連線端都帶著金鑰連線](#步驟-6確認每個連線端都帶著金鑰連線)
- [步驟 7：啟用強制驗證](#步驟-7啟用強制驗證)
- [步驟 8：收尾](#步驟-8收尾)

**日常維運**

- [新增一個子系統](#新增一個子系統)
- [換發金鑰](#換發金鑰)
- [撤銷一個連線端](#撤銷一個連線端)
- [緊急回復](#緊急回復)

**給開發者**

- [用戶端連線程式寫法](#用戶端連線程式寫法)

**參考資料**

- [設定欄位](#設定欄位)
- [Hub 方法與權限](#hub-方法與權限)
- [Log 訊息一覽](#log-訊息一覽)
- [疑難排解](#疑難排解)
- [Log 與安全注意事項](#log-與安全注意事項)
- [相關檔案](#相關檔案)
- [測試涵蓋範圍](#測試涵蓋範圍)
- [日後擴充：瀏覽器使用者 JWT](#日後擴充瀏覽器使用者-jwt)

---

## 第 0 章：開始前先懂三件事

### 1. 誰連到 ArmHub？

```mermaid
sequenceDiagram
    participant ARM as ARM 中心<br/>(Publisher)
    participant Hub as HubCenter /armhub
    participant MRA as 子系統 HIS2_MRA<br/>(Subscriber)

    MRA->>Hub: 連線（帶自己的金鑰）
    Hub-->>MRA: 驗證通過：角色 Subscriber、系統 HIS2_MRA
    MRA->>Hub: JoinSystemGroup("HIS2_MRA")
    ARM->>Hub: 連線（帶自己的金鑰）
    ARM->>Hub: SendToAll("PermissionCacheInvalidated", { UserIds })
    Hub-->>MRA: PermissionCacheInvalidated
    MRA->>MRA: 清除這些使用者的本機權限快取
```

| 角色 | 是誰 | 能做什麼 |
|---|---|---|
| **Publisher** | ARM 中心（HIS2_ARM_V2） | 發送通知給全部或指定子系統 |
| **Subscriber** | 各子系統（HIS2_MRA、HIS2_OPD…） | 加入自己系統的 Group、接收通知 |

### 2. 金鑰（Key）和雜湊（KeyHash）放在不同地方

每個連線端各有一把金鑰。HubCenter **只存雜湊**，明文金鑰只交給該連線端本身。

| 放在哪裡 | 內容 | 外洩會怎樣 |
|---|---|---|
| ARM 中心 / 各子系統的設定 | 明文 **Key** | 別人可以假冒該系統連線 → 必須換發 |
| HubCenter 的 `ArmHub:Clients` | **KeyHash**（SHA-256） | 無法反推出 Key，不能拿來連線 |

### 3. 上線分兩階段：先「過渡期」，再「強制驗證」

| 階段 | `RequireAuthentication` | 沒帶金鑰的連線 | 帶錯金鑰的連線 |
|---|---|---|---|
| 過渡期 | `false` | 允許，但記 Warning | **拒絕（401）** |
| 強制驗證 | `true` | 拒絕（401） | 拒絕（401） |

過渡期讓你可以一個系統一個系統慢慢換上金鑰，不必所有系統同時停機。
等 log 裡完全沒有匿名連線了，再切到強制驗證。

---

## 第 1 章：準備工作

開始前確認以下項目：

- [ ] 一台裝有 **PowerShell 7 以上（`pwsh`）** 的電腦，用來產生金鑰。
      Windows 內建的 Windows PowerShell 5.1 不行。檢查方式：
  ```powershell
  pwsh -v      # 應顯示 PowerShell 7.x
  ```
- [ ] 已取得本 repo（需要裡面的 `tools/New-ArmHubKey.ps1`）。
- [ ] 能修改並重新部署 **HubCenter** 的設定。
- [ ] 能修改 **ARM 中心**的設定並重啟。
- [ ] 能以系統管理員身分登入**各子系統的 IIS 主機**。
- [ ] 知道這個院區 HubCenter 的網址，例如三總正式環境為
      `https://his2hub01.ndmctsgh.edu.tw:448/armhub`。

---

## 新院區部署檢查清單

每個院區都要**自行產生金鑰**，不可沿用其他院區的設定檔。下面是整個流程的總覽，每一項都對應後面的詳細步驟：

- [ ] [步驟 1](#步驟-1列出這個院區的連線端)：列出 ARM 中心與每個子系統的 Name、Role、SystemId。
- [ ] [步驟 2](#步驟-2產生金鑰)：執行 `New-ArmHubKey.ps1`，一次產生全部金鑰。
- [ ] [步驟 3](#步驟-3把雜湊登錄到-hubcenter)：把雜湊貼進 HubCenter（保持 `RequireAuthentication: false`），部署並檢查啟動 log。
- [ ] [步驟 4](#步驟-4把金鑰交給-arm-中心)：把金鑰設定到 ARM 中心並重啟。
- [ ] [步驟 5](#步驟-5把金鑰交給各子系統)：把金鑰設定到各子系統並重啟。
- [ ] [步驟 6](#步驟-6確認每個連線端都帶著金鑰連線)：確認 HubCenter log 沒有「匿名連線」、「匿名呼叫」、「金鑰驗證失敗」。
- [ ] [步驟 7](#步驟-7啟用強制驗證)：把 `RequireAuthentication` 改為 `true`，再確認一次通知正常。
- [ ] [步驟 8](#步驟-8收尾)：刪除含明文金鑰的暫存檔。

> 漏掉步驟 3 就把 `RequireAuthentication` 設為 `true`，HubCenter 會直接啟動失敗並提示執行金鑰工具，不會帶著錯誤設定上線。

---

## 步驟 1：列出這個院區的連線端

先在紙上（或任何文件）列出所有要接 ArmHub 的系統。以三總為例：

| Name | Role | SystemId | 說明 |
|---|---|---|---|
| `ARM` | Publisher | `HIS2_ARM_V2` | ARM 中心，負責發通知 |
| `HIS2_MRA` | Subscriber | `HIS2_MRA` | 子系統 |
| `HIS2_OPD` | Subscriber | `HIS2_OPD` | 子系統 |

填表規則：

- **Name**：只用在 log 上顯示，好認就好；不可重複。
- **Role**：ARM 中心填 `Publisher`，子系統填 `Subscriber`。通常整個院區只有一個 Publisher。
- **SystemId**：必須和該子系統自己設定裡的 SystemId 相同（不分大小寫），它決定這個連線端能加入哪個 Group。
  工具會把 SystemId 一律轉成**大寫**存進 HubCenter。

✅ **完成的樣子**：你有一份完整清單，每個連線端一列。

---

## 步驟 2：產生金鑰

把步驟 1 的清單轉成 `Name:Role:SystemId` 格式（SystemId 和 Name 相同時可以省略），用逗號隔開，在 `pwsh` 裡執行：

```powershell
pwsh .\tools\New-ArmHubKey.ps1 -Client "HIS2_ARM_V2:Publisher,HIS2_MRA:Subscriber,HIS2_OPD:Subscriber" -ArmHubUrl https://hub.his2.internal/armhub
```

常用參數：

| 參數 | 用途 |
|---|---|
| `-Client` | 連線端清單（必填）。建議 Name 直接用系統代號（如 `HIS2_ARM_V2:Publisher`），讓 Name 與 SystemId 相同 |
| `-ArmHubUrl` | ArmHub 網址，會寫進輸出的 `SignalR` 區段。預設 `https://hub.his2.internal/armhub` |
| `-IisSiteFormat` | 子系統在 IIS 的站台路徑格式，`{0}` 代入 Name。預設 `Default Web Site/{0}`；若子系統是獨立站台，改用 `'{0}'` |
| `-RequireAuthentication` | 讓輸出的 HubCenter 設定直接是 `true`。**第一次設定不要加**；Hub 已經強制驗證後重新產生全部金鑰時才加 |
| `-OutFile keys.json` | 另存一份含明文 Key 的 JSON，方便交付。交付完一定要刪除 |

### 看懂輸出

工具會依「要貼到哪裡」分成四段（Key 與 KeyHash 每次執行都不同）：

```
════ 1. HubCenter：取代 appsettings.json 的 ArmHub 區段（只含雜湊，可進版控）════
{
  "ArmHub": {
    "RequireAuthentication": false,
    "Clients": [
      { "Name": "HIS2_ARM_V2", "Role": "Publisher", "SystemId": "HIS2_ARM_V2", "KeyHash": "9F86D0..." },
      { "Name": "HIS2_MRA", "Role": "Subscriber", "SystemId": "HIS2_MRA", "KeyHash": "60303A..." },
      ...
    ]
  }
}

════ 2. ARM 中心（Publisher）：HIS2_ARM_V2，SystemId=HIS2_ARM_V2 ════
擇一：
(A) ARM 伺服器上的 appsettings.json（不進版控）：以下列內容取代 SignalR 區段
{
  "SignalR": {
    "ArmHubUrl": "https://hub.his2.internal/armhub",
    "AccessKey": "O6CqOjgW..."
  }
}
(B) Linux systemd：...

════ 3. 子系統（Subscriber）：HIS2_MRA，SystemId=HIS2_MRA ════
擇一：
(A) HIS2_MRA 伺服器上的 appsettings.json（不進版控）：以下列內容取代 SignalR 區段
{
  "SignalR": {
    "ArmHubUrl": "https://hub.his2.internal/armhub",
    "AccessKey": "kT78coiL..."
  }
}
(B) IIS 站台環境變數：到 HIS2_MRA 的 IIS 主機，以「系統管理員」開啟 PowerShell，整段貼上執行...

════ 4. template 用的假值（可進版控，不含任何金鑰）════
HubCenter 的 appsettings.json.template：...
HIS2_ARM_V2（Publisher）/ HIS2_MRA（Subscriber）的 appsettings.json.template：...

════ 完成後確認 ════
...
```

| 輸出段落 | 交給誰 | 含明文 Key？ | 用在 |
|---|---|---|---|
| 1. HubCenter | HubCenter 管理者 | 否 | [步驟 3](#步驟-3把雜湊登錄到-hubcenter) |
| 2. ARM 中心 | ARM 管理者 | **是** | [步驟 4](#步驟-4把金鑰交給-arm-中心) |
| 3. 子系統 | 各子系統的管理者 | **是** | [步驟 5](#步驟-5把金鑰交給各子系統) |
| 4. template 假值 | 各專案的維護者 | 否 | 更新各 repo 的 `appsettings.json.template` |

⚠ **這個畫面請保持開著，或使用 `-OutFile` 存檔**。關掉之後明文 Key 就找不回來了，只能重新產生。

工具會直接報錯的情況：格式錯誤、Role 不是 Publisher/Subscriber、Name 重複。
沒有任何 Publisher 時會顯示警告。

---

## 步驟 3：把雜湊登錄到 HubCenter

1. 開啟 HubCenter 部署環境的 `appsettings.json`。
2. 用輸出第 1 段的內容**整段取代**原本的 `"ArmHub": { ... }` 區段。確認 `RequireAuthentication` 是 `false`。
3. 部署（或重啟）HubCenter。
4. 查看 HubCenter 的啟動 log。

✅ **成功的樣子**：

```
ArmHub 驗證設定：RequireAuthentication=False，已登錄 3 個連線端：HIS2_ARM_V2(Publisher, HIS2_ARM_V2), HIS2_MRA(Subscriber, HIS2_MRA), HIS2_OPD(Subscriber, HIS2_OPD)
ArmHub 未強制驗證（RequireAuthentication=false），匿名連線仍允許。確認所有連線端皆已帶金鑰後請改為 true
```

第二行是過渡期的正常提醒，現階段可以忽略。

❌ **看到這些就回頭檢查**：

| log | 問題 |
|---|---|
| `ArmHub 尚未登錄任何連線端金鑰` | 沒有貼上，或貼錯檔案 |
| `ArmHub 未登錄任何 Publisher` | 清單裡漏了 ARM 中心 |
| 程序啟動失敗，訊息含 `ArmHub:Clients 設定錯誤` | 某筆欄位缺漏、Role 拼錯、KeyHash 不是 64 字元 hex |

> 也可以用環境變數取代 `appsettings.json`（例如容器部署），寫法見[設定欄位](#設定欄位)。

---

## 步驟 4：把金鑰交給 ARM 中心

ARM 中心從設定 `SignalR:AccessKey` 讀取金鑰。依輸出第 2 段，**擇一**設定：

**(A) 用設定檔**：以輸出的內容取代 ARM 伺服器上 `appsettings.json` 的 `SignalR` 區段。
這份 `appsettings.json` 不可進版控（repo 裡只放填假值的 `appsettings.json.template`），並限制檔案權限：

```json
{
  "SignalR": {
    "ArmHubUrl": "https://hub.his2.internal/armhub",
    "AccessKey": "<ARM 的 Key>"
  }
}
```

> 發佈時會帶上**建置機**上的 `appsettings.json`。換建置機或用錯環境的設定建置，會把正式環境的金鑰蓋掉。

**(B) Linux systemd**：在服務單元的 `[Service]` 區段加上這行，然後重新載入並重啟：

```ini
Environment=SignalR__AccessKey=<ARM 的 Key>
```

```bash
sudo systemctl daemon-reload && sudo systemctl restart <服務名稱>
```

重啟 ARM 中心後檢查 ARM 的 log。

✅ **成功的樣子**：出現 `ARM Notification Service 已連線至 ArmHub`，而且沒有 `SignalR:AccessKey 未設定` 的 Warning。

---

## 步驟 5：把金鑰交給各子系統

每個子系統都要做一次。依輸出第 3 段中**屬於這個子系統**的那一段，**擇一**設定：

**(A) 用設定檔**：以輸出的 JSON 取代該子系統伺服器上 `appsettings.json` 的 `SignalR` 區段（同樣不可進版控），然後回收該站台的應用程式集區。

**(B) IIS 站台環境變數**：

1. 登入該子系統的 IIS 主機，**以系統管理員身分**開啟 PowerShell。
2. 把那一整段指令貼上執行。
   它會在 IIS 站台的 ASP.NET Core 環境變數加上 `SignalR__AccessKey`，重複執行會覆蓋舊值，重新部署也不會被蓋掉。
   如果站台路徑不是 `Default Web Site/<Name>`，先修改指令開頭的 `$site`。
3. 看到 `已設定 <站台> 的 SignalR__AccessKey` 後，回收該站台的應用程式集區（或重啟站台），讓設定生效。

兩種都設了的話，環境變數優先。設定完查看該子系統的 log。

> 子系統另外還需要 `ArmClientOptions`（SystemPassword、Valkey 唯讀連線等），請用 HIS2_ARM_V2 repo 的
> [`tools/ArmSecretTool`](https://github.com/auxotsgh86/HIS2_ARM_V2/blob/main/tools/ArmSecretTool/README.md) 產生。
> 只為**單一**系統產生或換發 ArmHub 金鑰時，也可以直接用 ArmSecretTool（不需 PowerShell 7）：
> ARM 用 `arm --generate access-key --armhub-url …`，子系統用 `subsystem … --generate access-key`。
> 兩者產生的金鑰格式與雜湊方式相同，輸出的 HubCenter `Clients` 項目可直接貼上。

✅ **成功的樣子**：依序出現
`ArmNotificationObserver 已連線至 ArmHub` → `已加入 Group sys:<SystemId>`。

❌ 出現 `ArmHub 拒絕連線（401）`：這個子系統的金鑰和 HubCenter 登錄的雜湊不符，多半是貼錯了別的系統的那一段。

---

## 步驟 6：確認每個連線端都帶著金鑰連線

所有系統都重啟完之後，到 HubCenter 的 log 檢查。

✅ **每個連線端都應該出現**：

```
ArmHub 連線。Client=HIS2_MRA, Role=Subscriber, SystemId=HIS2_MRA, ...
ArmHub 加入 Group。Client=HIS2_MRA, ..., Group=sys:HIS2_MRA
```

❌ **以下訊息應該完全消失**（若還有，代表某個系統沒換到金鑰，從 RemoteIp 找出是哪一台）：

- `ArmHub 匿名連線（過渡期允許）`
- `ArmHub 匿名呼叫 ...（過渡期允許）`
- `ArmHub 金鑰驗證失敗`

### 選用：直接測試某把金鑰是否有效

```powershell
# 200 = 金鑰有效；401 = 金鑰無效
Invoke-WebRequest -Method Post `
  -Uri "https://his2hub01.ndmctsgh.edu.tw:448/armhub/negotiate?negotiateVersion=1" `
  -Headers @{ Authorization = "Bearer <Key>" } |
  Select-Object StatusCode
```

最後實際做一次權限異動，確認子系統有收到通知、清掉快取。

---

## 步驟 7：啟用強制驗證

1. 把 HubCenter `appsettings.json` 的 `RequireAuthentication` 改為 `true` 並存檔。
   - 用 `appsettings.json` 設定時，存檔後**自動生效，不需重啟**。
   - 用環境變數設定時，需要重啟 HubCenter。
2. 再做一次權限異動，確認各子系統仍收得到通知。

✅ **成功的樣子**：重啟後的啟動 log 是 `RequireAuthentication=True`，且不再出現「未強制驗證」的 Warning。

出問題時，把 `RequireAuthentication` 改回 `false` 即可恢復（見[緊急回復](#緊急回復)）。

---

## 步驟 8：收尾

- [ ] 刪除 `-OutFile` 產生的 Key 檔（若有使用）。
- [ ] 確認明文 Key 沒有出現在任何版控、聊天記錄或共用資料夾。
- [ ] 記錄這個院區的連線端清單（只記 Name / Role / SystemId，不記 Key），方便日後維運。

🎉 這個院區的 ArmHub 設定完成。

---

## 新增一個子系統

院區已經上線後，要多接一個子系統（例如 `HIS2_ER`）：

1. 只為它產生金鑰；HubCenter 已經強制驗證的話加上 `-RequireAuthentication`：
   ```powershell
   pwsh .\tools\New-ArmHubKey.ps1 -Client "HIS2_ER:Subscriber" -RequireAuthentication
   ```
2. ⚠ **不要整段取代** HubCenter 的 ArmHub 區段——那樣會把其他連線端都刪掉。
   只把輸出第 1 段 `Clients` 裡的**那一筆物件**加進現有的 `Clients` 陣列。
3. 重啟 HubCenter，確認啟動 log 的連線端數量加一。
4. 依[步驟 5](#步驟-5把金鑰交給各子系統) 設定該子系統並重啟。

---

## 換發金鑰

金鑰外洩、或定期更換時使用。流程不會中斷服務：

1. 產生新金鑰（Name 加上後綴以區分，Role 與 SystemId 不變）：
   ```powershell
   pwsh .\tools\New-ArmHubKey.ps1 -Client "HIS2_MRA-new:Subscriber:HIS2_MRA"
   ```
2. 在 HubCenter 的 `Clients` **新增**這一筆，讓新舊兩筆並存，然後重啟 HubCenter：
   ```json
   "Clients": [
     { "Name": "HIS2_MRA",     "Role": "Subscriber", "SystemId": "HIS2_MRA", "KeyHash": "<舊 KeyHash>" },
     { "Name": "HIS2_MRA-new", "Role": "Subscriber", "SystemId": "HIS2_MRA", "KeyHash": "<新 KeyHash>" }
   ]
   ```
3. 依[步驟 5](#步驟-5把金鑰交給各子系統) 把新 Key 設到該子系統並重啟。
4. 確認 HubCenter log 出現 `ArmHub 連線。Client=HIS2_MRA-new`。
5. 刪除舊的那筆，再重啟 HubCenter。

---

## 撤銷一個連線端

從 HubCenter 的 `Clients` 刪除該筆並重啟 HubCenter。之後這把金鑰連線會得到 401。

---

## 緊急回復

強制驗證後若有系統收不到通知、又無法馬上查出原因：

1. 把 HubCenter 的 `RequireAuthentication` 改回 `false`（`appsettings.json` 存檔即生效）。
2. 沒帶金鑰的系統恢復可以連線（會記 Warning）。
3. 依[疑難排解](#疑難排解)找出原因，修好後再回到[步驟 7](#步驟-7啟用強制驗證)。

注意：回復後，**帶錯金鑰**的連線仍會被拒絕，必須修正該系統的金鑰或先移除它的金鑰設定。

---

## 用戶端連線程式寫法

這一節給維護 ARM 中心與子系統程式（HIS2_ARM_KEYDB 的 `ArmNotificationService` / `ArmNotificationObserver`）的開發者參考。

金鑰以 SignalR 標準方式帶入：.NET 用戶端設定 `AccessTokenProvider`，negotiate 時會帶 `Authorization: Bearer <Key>`。
瀏覽器 WebSocket 無法設定 header，會改用 `access_token` 查詢字串；HubCenter 兩種都支援。
金鑰隨請求傳送，**一律使用 https**。

### ARM 中心（Publisher）

```csharp
_hubConnection = new HubConnectionBuilder()
    .WithUrl(armHubUrl, options =>
    {
        // accessKey 來自設定 SignalR:AccessKey
        options.AccessTokenProvider = () => Task.FromResult<string?>(accessKey);
    })
    .WithAutomaticReconnect()
    .Build();

// 通知全部子系統
await _hubConnection.InvokeAsync(
    "SendToAll",
    "PermissionCacheInvalidated",
    new { UserIds = new[] { "A001", "A002" } },
    cancellationToken);

// 只通知 HIS2_MRA（Group 名稱須使用 HubCenter 設定中的 SystemId，即大寫）
await _hubConnection.InvokeAsync(
    "SendToGroup",
    "sys:HIS2_MRA",
    "PermissionCacheInvalidated",
    new { UserIds = new[] { "A001" } },
    cancellationToken);
```

### 子系統（Subscriber）

```csharp
_connection = new HubConnectionBuilder()
    .WithUrl(armHubUrl, options =>
    {
        options.AccessTokenProvider = () => Task.FromResult<string?>(accessKey);
    })
    .WithAutomaticReconnect()
    .Build();

_connection.On<PermissionCacheInvalidatedEvent>(
    "PermissionCacheInvalidated",
    evt => { /* 清除 evt.UserIds 的本機快取 */ });

// 重新連線後 Group 成員資格會消失，必須重新加入
_connection.Reconnected += async _ =>
    await _connection.InvokeAsync("JoinSystemGroup", systemId);

await _connection.StartAsync(cancellationToken);
await _connection.InvokeAsync("JoinSystemGroup", systemId, cancellationToken);
```

```csharp
public sealed record PermissionCacheInvalidatedEvent(string[] UserIds);
```

> `JoinSystemGroup` 的參數必須等於 HubCenter 設定中該金鑰的 `SystemId`（不分大小寫），否則會丟出 `HubException`。
> 實際加入的 Group 一律以 HubCenter 設定的 `SystemId` 組成（SignalR Group 名稱分大小寫）。

---

## 設定欄位

HubCenter `appsettings.json`：

```json
{
  "ArmHub": {
    "RequireAuthentication": false,
    "Clients": [
      { "Name": "HIS2_ARM_V2", "Role": "Publisher",  "SystemId": "HIS2_ARM_V2", "KeyHash": "<64 字元 hex>" },
      { "Name": "HIS2_MRA", "Role": "Subscriber", "SystemId": "HIS2_MRA",    "KeyHash": "<64 字元 hex>" }
    ]
  }
}
```

| 欄位 | 說明 |
|---|---|
| `RequireAuthentication` | `false`：過渡期，匿名連線仍允許但記 Warning。`true`：只接受有效金鑰。以 `appsettings.json` 設定時可熱更新 |
| `Clients[].Name` | 連線端名稱，用於 log |
| `Clients[].Role` | `Publisher` 或 `Subscriber`（大小寫須一致） |
| `Clients[].SystemId` | 須與子系統的 SystemId 相同，決定可加入的 Group |
| `Clients[].KeyHash` | 金鑰 UTF-8 位元組的 SHA-256，64 字元 hex（大小寫皆可） |

### 以環境變數設定

用雙底線表示階層，陣列以索引表示（容器或 Kubernetes 部署時適用）：

```powershell
$env:ArmHub__RequireAuthentication = "true"
$env:ArmHub__Clients__0__Name      = "ARM"
$env:ArmHub__Clients__0__Role      = "Publisher"
$env:ArmHub__Clients__0__SystemId  = "HIS2_ARM_V2"
$env:ArmHub__Clients__0__KeyHash   = "<KeyHash>"
```

### 自行驗算 KeyHash

```powershell
$key = "<Key>"
[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($key)))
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

- Group 命名慣例：`sys:{SystemId}`，例如 `sys:HIS2_MRA`。
- `SendToAll` 會送給**除了呼叫端以外**的所有連線。
- 若連線建立後才把 `RequireAuthentication` 改為 `true`，既有匿名連線的後續呼叫會收到 `HubException("未驗證的連線")`。

---

## Log 訊息一覽

HubCenter 的 ArmHub 相關 log（啟動狀態的 category 為 `HIS2_HubCenterApi.ArmHub`，不含 KeyHash）：

**啟動失敗**（程序直接結束）：

| 訊息 | 原因 |
|---|---|
| `ArmHub:Clients 設定錯誤：...` | 某筆 Clients 欄位缺漏或格式錯誤 |
| `ArmHub:RequireAuthentication=true 但 ArmHub:Clients 為空，...` | 強制驗證但沒有登錄任何金鑰 |

**啟動時**：

| 等級 | 訊息 | 意義 |
|---|---|---|
| Information | `ArmHub 驗證設定：RequireAuthentication=...，已登錄 N 個連線端：...` | 正常，對照是否與預期一致 |
| Warning | `ArmHub 尚未登錄任何連線端金鑰...` | 忘了產生或貼上金鑰；目前全部是匿名連線 |
| Warning | `ArmHub 未登錄任何 Publisher...` | ARM 中心帶金鑰連線會被拒，無法發送通知 |
| Warning | `ArmHub 未強制驗證（RequireAuthentication=false）...` | 過渡期提醒 |

**執行中**：

| 等級 | 訊息 | 意義 |
|---|---|---|
| Information | `ArmHub 連線。Client=...` | 帶有效金鑰連線 |
| Information | `ArmHub 加入 Group。...` | 子系統已加入自己的 Group |
| Warning | `ArmHub 匿名連線（過渡期允許）` | 有系統沒帶金鑰 |
| Warning | `ArmHub 匿名呼叫 ...（過渡期允許）` | 沒帶金鑰的連線呼叫了方法 |
| Warning | `ArmHub 金鑰驗證失敗` | 有系統帶了錯的金鑰 |
| Warning | `ArmHub 拒絕匿名連線（RequireAuthentication=true）` | 強制驗證後仍有系統沒帶金鑰 |
| Warning | `ArmHub 權限不足：...` | Subscriber 想發送，或想加入別的系統的 Group |

---

## 疑難排解

| 症狀 | 可能原因 | 處理 |
|---|---|---|
| HubCenter 啟動失敗，訊息含 `ArmHub:Clients 設定錯誤` | 某筆欄位缺漏、Role 拼錯、KeyHash 不是 64 字元 hex、或把 Clients 寫成字串陣列 | 檢查每一筆皆為完整物件 |
| HubCenter 啟動失敗，訊息含 `RequireAuthentication=true 但 ArmHub:Clients 為空` | 強制驗證但尚未登錄金鑰 | 回到[步驟 2](#步驟-2產生金鑰)；或先改回 `false` |
| 啟動 log 出現「尚未登錄任何連線端金鑰」 | 部署時漏了登錄金鑰 | 回到[步驟 3](#步驟-3把雜湊登錄到-hubcenter) |
| `New-ArmHubKey.ps1` 報 `#Requires` 或找不到 `RandomNumberGenerator.GetBytes` | 用 Windows PowerShell 5.1 執行 | 改用 `pwsh`（PowerShell 7） |
| 新增子系統後，其他系統全部連不上 | 用工具輸出整段取代了 `Clients` | 把原本的連線端加回 `Clients`，見[新增一個子系統](#新增一個子系統) |
| 用戶端 `StartAsync` 拋出 `HttpRequestException`（401） | 金鑰錯誤；或 `RequireAuthentication=true` 但未帶金鑰 | 用[步驟 6](#選用直接測試某把金鑰是否有效) 的指令檢查金鑰；查 HubCenter 是否有 `金鑰驗證失敗` |
| `SendToAll` 拋出 `HubException: 權限不足：僅 Publisher 可呼叫` | 使用的是 Subscriber 金鑰 | ARM 中心改用 Role=Publisher 的金鑰 |
| `JoinSystemGroup` 拋出 `HubException: 權限不足：只能操作本身系統的 Group` | 子系統的 SystemId 與 HubCenter 設定的不一致 | 兩邊改為相同 |
| 子系統收不到 `SendToGroup` | 未呼叫 `JoinSystemGroup`、重連後沒有重新加入、或 Group 名稱大小寫和設定不同 | 在 `Reconnected` 事件重新加入；`SendToGroup` 使用設定中的 SystemId |
| 子系統改了 IIS 環境變數但沒生效 | 應用程式集區未回收 | 回收應用程式集區或重啟站台 |

---

## Log 與安全注意事項

- 金鑰與 `access_token` 不會寫入應用程式 log；驗證失敗、權限不足只記連線端名稱、IP 與 ConnectionId。
- `Logging:LogLevel:Microsoft.AspNetCore` 請保持 `Warning`。調為 `Information` 時，ASP.NET Core Hosting 會記錄完整請求 URL，
  若用戶端使用 `access_token` 查詢字串，金鑰會進入 log。
- IIS、反向代理或 Ingress 的存取 log 預設會記錄查詢字串；若有用戶端走查詢字串，請設定遮蔽或排除 `access_token`。
  .NET 用戶端（非瀏覽器）以 header 帶金鑰，不受此影響。
- 明文 Key 不要提交到版控；使用不進版控的設定檔、環境變數或 IIS 應用程式設定。KeyHash 則可以進版控。
- `Program.cs` 開頭的 `SuppressAutoDefaultScheme` 開關**不可移除**：.NET 7 起只註冊一個驗證 scheme 時會自動成為預設，
  `ArmHubKey` 將套用到 `/notifyhub`、`/syshub` 等所有請求（有測試會抓到）。

---

## 相關檔案

```
his2_hubcenterapi/
├─ HIS2_HubCenterApi/
│  ├─ Program.cs                      # 驗證、policy 註冊與 /armhub 對應
│  ├─ appsettings.json.template       # ArmHub 設定範本（假值）
│  ├─ ArmHubAuth/
│  │  ├─ README.md                    # 本文件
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
