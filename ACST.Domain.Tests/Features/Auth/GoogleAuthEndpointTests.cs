using System.Reflection;
using ACST.Api.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Xunit;

namespace ACST.Domain.Tests.Features.Auth;

public sealed class GoogleAuthEndpointTests
{
    [Fact]
    [Trait("Category", "security")]
    public void GoogleEndpoint_AllowsAnonymousAccessUnderTheAuthRateLimit()
    {
        // Arrange
        var action = typeof(AuthController).GetMethod(nameof(AuthController.GoogleLogin))!;

        // Act
        var route = action.GetCustomAttribute<HttpPostAttribute>()?.Template;
        var allowsAnonymous = action.IsDefined(typeof(AllowAnonymousAttribute));
        var policy = (action.GetCustomAttribute<EnableRateLimitingAttribute>() ?? typeof(AuthController).GetCustomAttribute<EnableRateLimitingAttribute>())?.PolicyName;

        // Assert
        Assert.Equal("google", route);
        Assert.True(allowsAnonymous);
        Assert.Equal("auth-policy", policy);
    }
}
