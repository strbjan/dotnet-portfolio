var builder = WebApplication.CreateBuilder(args);
var port = builder.Configuration.GetValue("FreeSize:Port", 5081);
if (port is < 1 or > 65535)
{
    throw new InvalidOperationException("FreeSize:Port must be between 1 and 65535.");
}

builder.WebHost.ConfigureKestrel(options => options.ListenLocalhost(port));
builder.Services.AddRazorPages();

var app = builder.Build();
app.Use(async (context, next) =>
{
    if (!string.Equals(context.Request.Host.Host, "localhost", StringComparison.OrdinalIgnoreCase) &&
        context.Request.Host.Host is not ("127.0.0.1" or "[::1]" or "::1"))
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }

    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Content-Security-Policy"] =
        "default-src 'self'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'";
    await next();
});
app.UseStaticFiles();
app.MapRazorPages();
app.Run();
