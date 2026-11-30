using HIS2_HubCenterApi.ArmHubAuth;
using HIS2_HubCenterApi.PubLib;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using System.Collections.Concurrent;

// .NET 7+ 只註冊一個 scheme 時會自動設為預設；ArmHubKey 只能套用在 /armhub，故關閉此行為
AppContext.SetSwitch("Microsoft.AspNetCore.Authentication.SuppressAutoDefaultScheme", true);

var builder = WebApplication.CreateBuilder(args);


//重點--------------------------------------------------
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials()
            .SetIsOriginAllowed(_ => true);  
    });
});
//--------------------------------------------------------

//builder.Services.AddSignalR();
builder.Services.AddSignalR(options =>
{
    // 客戶端允許多久沒收到訊號才判定斷線（建議 >= KeepAliveInterval * 3）
    options.ClientTimeoutInterval = TimeSpan.FromSeconds(90);

    // Server 定期送心跳封包，預設 15 秒
    options.KeepAliveInterval = TimeSpan.FromSeconds(15);

    // （可選）傳輸模式強制用 WebSockets
    //options.EnableDetailedErrors = true;
});

// ArmHub 驗證：只透過 ArmHub.Connect policy 套用在 /armhub，不設預設 scheme、不設 FallbackPolicy
builder.Services.AddOptions<ArmHubOptions>()
    .Bind(builder.Configuration.GetSection(ArmHubOptions.SectionName))
    .Validate(ArmHubOptions.IsValid, "ArmHub:Clients 設定錯誤：Name、SystemId 必填，Role 須為 Publisher/Subscriber，KeyHash 須為 64 字元 hex")
    .Validate(ArmHubOptions.HasClientsWhenRequired, "ArmHub:RequireAuthentication=true 但 ArmHub:Clients 為空，所有連線都會被拒絕。請先以 tools/New-ArmHubKey.ps1 產生金鑰並登錄")
    .ValidateOnStart();

builder.Services.AddAuthentication()
    .AddScheme<AuthenticationSchemeOptions, ArmHubKeyAuthenticationHandler>(ArmHubAuthDefaults.KeyScheme, null);

builder.Services.AddSingleton<IAuthorizationHandler, ArmHubConnectHandler>();
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(ArmHubAuthDefaults.ConnectPolicy, policy => policy
        .AddAuthenticationSchemes(ArmHubAuthDefaults.KeyScheme)
        .AddRequirements(new ArmHubConnectRequirement()));
});










builder.Services.AddControllers();
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();

app.LogArmHubStatus();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

//重點--------------------------------------------------
app.UseCors(); // ✅ 請務必放在 app.UseRouting() 之後、MapHub 之前
app.MapHub<ChatHubLib>("/notifyhub");
app.MapHub<SysHubLib>("/syshub");
app.MapHub<ArmHubLib>(ArmHubAuthDefaults.HubPath)      // ARM 權限快取失效專用
    .RequireAuthorization(ArmHubAuthDefaults.ConnectPolicy);
//--------------------------------------------------------


app.Run();
