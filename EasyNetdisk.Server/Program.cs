using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Data.Sqlite;

namespace EasyNetdisk.Server;

public class Program
{
    public static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Services.AddControllers();
        builder.Services.AddOpenApi();
        builder.Services.AddSingleton<Store>();
        builder.Services.AddDiskIdentity();
        builder.Services.AddSingleton<TransferQueue>();
        builder.Services.AddHostedService<StorageCleanup>();
        builder.Services.AddAuthorization(options =>
            options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

        var app = builder.Build();
        _ = app.Services.GetRequiredService<Store>();
        // The only trusted reverse proxy is the local Nginx instance.
        app.UseForwardedHeaders(new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            ForwardLimit = 1
        });
        app.Use(async (ctx, next) =>
        {
            ctx.Response.Headers.CacheControl = "private, no-store";
            ctx.Response.Headers.XContentTypeOptions = "nosniff";
            if (!app.Environment.IsDevelopment() && !ctx.Request.IsHttps &&
                ctx.Request.Path != "/api/health")
            {
                ctx.Response.StatusCode = 400;
                return;
            }

            try { await next(); }
            catch (Exception ex)
            {
                if (ctx.Response.HasStarted || ctx.RequestAborted.IsCancellationRequested)
                {
                    ctx.Abort();
                    return;
                }
                var (status, message) = ex switch
                {
                    ApiError error => (error.Status, error.Message),
                    BadHttpRequestException bad => (bad.StatusCode, "请求无效"),
                    SqliteException { SqliteErrorCode: 19 } => (409, "名称或数据冲突"),
                    SqliteException { SqliteErrorCode: 5 or 6 } => (503, "请稍后重试"),
                    SqliteException { SqliteErrorCode: 13 } => (507, "空间不足"),
                    OperationCanceledException => (409, "传输已停止"),
                    _ => (500, "服务器异常")
                };
                if (status >= 500 && ex is not ApiError)
                    app.Logger.LogError(ex, "Request failed. Trace {Trace}", ctx.TraceIdentifier);
                ctx.Response.Clear();
                ctx.Response.StatusCode = status;
                await ctx.Response.WriteAsJsonAsync(new { error = message, traceId = ctx.TraceIdentifier });
            }
        });
        app.UseRouting();
        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseAuthorization();
        if (app.Environment.IsDevelopment()) app.MapOpenApi().AllowAnonymous();
        app.MapGet("/api/health", (Store store) =>
        {
            using var db = store.Open();
            using var cmd = db.Cmd("SELECT 1 FROM users LIMIT 1");
            cmd.ExecuteScalar();
            return Results.Ok(new { status = "ok" });
        }).AllowAnonymous();
        app.MapControllers();
        app.Run();
    }
}
