# HIS2_HubCenterApi

院內 SignalR 推播中心（.NET 8）。提供下列 Hub：

| 路徑 | 類別 | 用途 | 驗證 | 說明文件 |
|---|---|---|---|---|
| `/notifyhub` | `ChatHubLib` | 一般訊息、對話 | 無 | — |
| `/syshub` | `SysHubLib` | 系統訊息 | 無 | — |
| `/armhub` | `ArmHubLib` | HIS2 ARM V2 權限快取失效通知 | 服務金鑰 | [ArmHub 說明](HIS2_HubCenterApi/ArmHubAuth/README.md) |

本專案沒有資料庫，也沒有對外的 HTTP API（`NotifyController` 目前沒有 action）。

> **部署到新院區時**，必須為該院區重新產生 ArmHub 金鑰，請依
> [新院區部署檢查清單](HIS2_HubCenterApi/ArmHubAuth/README.md#新院區部署檢查清單)逐項完成。

## 專案結構

```
his2_hubcenterapi/
├─ global.json                  # 固定使用 .NET SDK 8
├─ HIS2_HubCenterApi.sln
├─ HIS2_HubCenterApi/
│  ├─ Program.cs                # DI、CORS、驗證、Hub 對應
│  ├─ appsettings.json
│  ├─ appsettings.json.template # 設定範本（假值）
│  ├─ ArmHubAuth/               # ArmHub 驗證與說明文件
│  ├─ Controllers/
│  └─ Publib/                   # 各 Hub 實作
├─ HIS2_HubCenterApi.Tests/     # 整合測試（xUnit）
└─ tools/                       # 維運工具（New-ArmHubKey.ps1）
```

## 建置與執行

需求：.NET SDK 8。`global.json` 指定 `8.0.x`，會自動挑選已安裝的最新 8.0 SDK。

```powershell
dotnet build HIS2_HubCenterApi.sln
dotnet run   --project HIS2_HubCenterApi
```

正式環境部署於 `https://his2hub01.ndmctsgh.edu.tw:448`。

## 測試

```powershell
dotnet test HIS2_HubCenterApi.Tests\HIS2_HubCenterApi.Tests.csproj
```

測試會在隨機 port 啟動真正的 HubCenter 程序（`dotnet HIS2_HubCenterApi.dll`），以 SignalR 用戶端實際連線；
設定經命令列參數覆寫，log 以 JSON console 格式擷取後比對。因此需先建置主專案（`dotnet test` 會自動處理）。

> 內網沒有 `Microsoft.AspNetCore.Mvc.Testing` 與 8.x 版 `TestHost`，所以不使用 `WebApplicationFactory`。

## 疑難排解

| 症狀 | 原因 | 處理 |
|---|---|---|
| `dotnet build` 出現 NU1101，找不到 `Microsoft.NETCore.App.Ref` | 以 SDK 10 離線編譯 net8，缺 targeting pack | 確認 `global.json` 存在且已安裝 SDK 8 |
| 切換 SDK 後出現 `MSB4014` SDK resolver 錯誤 | 先前 SDK 的 MSBuild 節點仍在執行 | 執行 `dotnet build-server shutdown` 後重新建置 |
