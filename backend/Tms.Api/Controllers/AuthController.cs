using Microsoft.AspNetCore.Mvc;
using Tms.Api.Models.Auth;
using Tms.Infrastructure.Security;

namespace Tms.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class AuthController(IConfiguration configuration, IJwtTokenService jwtTokenService) : ControllerBase
{
    [HttpPost("login")]
    public ActionResult<object> Login([FromBody] AdminLoginRequest request)
    {
        var configuredUsername = configuration["AdminAuth:Username"] ?? "admin";
        var configuredPasswordHash = configuration["AdminAuth:PasswordHash"];

        if (string.IsNullOrWhiteSpace(configuredPasswordHash))
        {
            return Problem("Missing AdminAuth:PasswordHash configuration.");
        }

        var isValid = string.Equals(request.Username, configuredUsername, StringComparison.Ordinal)
            && BCrypt.Net.BCrypt.Verify(request.Password, configuredPasswordHash);

        if (!isValid)
        {
            return Unauthorized();
        }

        return Ok(new
        {
            token = jwtTokenService.CreateAdminToken(request.Username)
        });
    }
}
