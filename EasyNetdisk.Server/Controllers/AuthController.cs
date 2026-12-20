using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EasyNetdisk.Server;

public record LoginBody(string? Username, string? Password);
public record ChangePasswordBody(string? CurrentPassword, string? NewPassword);

[Route("api/auth")]
[RequestSizeLimit(8192)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AuthController(AccountService accounts) : ApiController
{
    [HttpPost("register"), AllowAnonymous]
    public SessionInfo Register([FromBody] LoginBody body) =>
        accounts.Register(body.Username, body.Password);

    [HttpPost("login"), AllowAnonymous]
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

    [HttpPost("password")]
    public IActionResult ChangePassword([FromBody] ChangePasswordBody body)
    {
        accounts.ChangePassword(UserId, body.CurrentPassword, body.NewPassword);
        return NoContent();
    }
}
