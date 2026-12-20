using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace EasyNetdisk.Server;

public record LoginBody(string? Username, string? Password);
public record RegisterBody(string? Username, string? Password, string? InviteCode = null);
public record ChangePasswordBody(string? CurrentPassword, string? NewPassword);

[Route("api/auth")]
[RequestSizeLimit(8192)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AuthController(AccountService accounts, IConfiguration config) : ApiController
{
    [HttpPost("register"), AllowAnonymous, EnableRateLimiting("credentials")]
    public SessionInfo Register([FromBody] RegisterBody body)
    {
        var invite = config["Identity:InviteCode"];
        if (!string.IsNullOrEmpty(invite) && !CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(invite)),
            SHA256.HashData(Encoding.UTF8.GetBytes(body.InviteCode ?? ""))))
            throw new ApiError(403, "邀请码无效");
        return accounts.Register(body.Username, body.Password);
    }

    [HttpPost("login"), AllowAnonymous, EnableRateLimiting("credentials")]
    public SessionInfo Login([FromBody] LoginBody body) =>
        accounts.Login(body.Username, body.Password);

    [HttpGet("me")]
    public object Me() => new { userId = UserId, username = User.Identity!.Name };

    [HttpPost("logout")]
    public IActionResult Logout()
    {
        accounts.Logout(UserId, User.FindFirst(ClaimTypes.Sid)!.Value);
        return NoContent();
    }

    [HttpPost("logout-all")]
    public IActionResult LogoutAll()
    {
        accounts.Logout(UserId, null);
        return NoContent();
    }

    [HttpPost("password"), EnableRateLimiting("credentials")]
    public IActionResult ChangePassword([FromBody] ChangePasswordBody body)
    {
        accounts.ChangePassword(UserId, body.CurrentPassword, body.NewPassword);
        return NoContent();
    }
}
