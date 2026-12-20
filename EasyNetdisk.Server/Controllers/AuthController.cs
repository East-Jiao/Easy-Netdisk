using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace EasyNetdisk.Server;

public record LoginBody(string? Username, string? Password);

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
}
