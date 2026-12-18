namespace PhoneControl;

public static class ServiceHost
{
    public const string ServiceName = "PhoneControl";

    public static async Task<int> RunAsync(string[] args)
    {
        var store = new DeviceStore();
        store.EnsureDir();
        var config = store.LoadConfig();

        // Slim builder: only what a small JSON endpoint needs (no MVC, HTTPS dev certs, IIS, etc.).
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = args.Where(a => a != "serve").ToArray(),
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Host.UseWindowsService(o => o.ServiceName = ServiceName);
        builder.Logging.AddProvider(new FileLogProvider(store.DataDir));
        builder.WebHost.ConfigureKestrel(k =>
        {
            var bind = System.Net.IPAddress.Parse(config.Bind);
            if (bind.Equals(System.Net.IPAddress.Any)) k.ListenAnyIP(config.Port);
            else k.Listen(bind, config.Port);
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = Protocol.MaxBodyBytes;
        });

        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton(config);
        builder.Services.AddSingleton<CommandAuth>();
        builder.Services.AddSingleton<RulesStore>();
        builder.Services.AddSingleton<ActivityLog>();
        builder.Services.AddSingleton<AppCatalog>();
        builder.Services.AddSingleton<AgentHost>();
        builder.Services.AddSingleton<ProcessGate>();
        builder.Services.AddSingleton<GateManager>();
        builder.Services.AddSingleton<Updater>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<Updater>());
        builder.Services.AddHostedService(sp => sp.GetRequiredService<GateManager>());
        builder.Services.AddSingleton<RuleCommands>();
        builder.Services.AddSingleton<Actions>();
        builder.Services.AddSingleton<CommandProcessor>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<AgentHost>());
        builder.Services.AddHostedService<UsageMonitor>();
        builder.Services.AddSingleton<ClockKeeper>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<ClockKeeper>());
        builder.Services.AddSingleton<SiteBlocker>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<SiteBlocker>());
        builder.Services.AddHostedService<UsbFirewall>();
        builder.Services.AddSingleton<UsbKeyWatcher>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<UsbKeyWatcher>());

        var app = builder.Build();
        // The clock must be pinned before any rule runs.
        app.Services.GetRequiredService<ClockKeeper>();
        MemoryTrim.After(TimeSpan.FromSeconds(45));
        app.MapPost(Protocol.CommandPath, async (HttpContext ctx, CommandProcessor processor) =>
        {
            byte[] body;
            using (var ms = new MemoryStream())
            {
                await ctx.Request.Body.CopyToAsync(ms);
                body = ms.ToArray();
            }
            var remote = ctx.Connection.RemoteIpAddress;
            var result = await processor.ProcessAsync(body, ctx.Request.Headers[Protocol.SignatureHeader],
                                                       Net.Classify(remote), remote?.ToString() ?? "?");
            ctx.Response.StatusCode = result.Status;
            ctx.Response.ContentType = "application/json";
            if (result.Signature is not null) ctx.Response.Headers[Protocol.SignatureHeader] = result.Signature;
            await ctx.Response.Body.WriteAsync(result.Body);
        });
        // Telefon uygulamasını yerel ağdan indirme: yalnızca bilgisayardaki pencereden açılan,
        // 15 dakika geçerli tek bir bağlantı ile.
        app.MapGet("/download/{token}/Pock.apk", (string token, AgentHost agent) =>
            agent.IsValidApkToken(token) && File.Exists(AgentHost.ApkPath)
                ? Results.File(AgentHost.ApkPath, "application/vnd.android.package-archive", "Pock.apk")
                : Results.NotFound());
        app.Logger.LogInformation("Pock {Version} listening on port {Port}. Data: {Dir}", Updater.CurrentVersion, config.Port, store.DataDir);

        await app.RunAsync();
        return 0;
    }
}
