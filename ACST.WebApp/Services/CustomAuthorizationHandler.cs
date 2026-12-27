using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ACST.WebApp.Services;

public sealed class CustomAuthorizationHandler(AuthStateService authState) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            // The renewal must finish even if this request is cancelled, or the new refresh token would be lost.
            var token = await authState.GetAccessTokenAsync(async refreshToken =>
            {
                using var refreshRequest = new HttpRequestMessage(HttpMethod.Post, new Uri(request.RequestUri!, "/api/Auth/refresh-token"))
                {
                    Content = JsonContent.Create(new { refreshToken })
                };
                return await base.SendAsync(refreshRequest, CancellationToken.None);
            }, cancellationToken);

            if (!string.IsNullOrEmpty(token))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[CustomAuthorizationHandler] Warning: Could not retrieve auth session token: {ex.Message}");
        }

        return await base.SendAsync(request, cancellationToken);
    }
}
