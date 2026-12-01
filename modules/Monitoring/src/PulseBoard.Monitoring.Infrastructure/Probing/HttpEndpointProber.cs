using System.Net;
using PulseBoard.Monitoring.Application.Abstractions;
using PulseBoard.Monitoring.Domain.Checks;

namespace PulseBoard.Monitoring.Infrastructure.Probing;

/// <summary>
/// Probes an endpoint with GET. Personal checks can follow one canonical redirect to a www hostname.
/// The check's failure threshold absorbs transient failures without retrying individual probes.
/// Connections go through <see cref="SafeSocketConnector"/>, which blocks private and reserved addresses.
/// </summary>
public sealed class HttpEndpointProber(HttpClient httpClient, TimeProvider clock, bool followCanonicalWww = false)
    : IOwnedEndpointProber
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public async Task<CheckOutcome> ProbeAsync(Uri url, CancellationToken cancellationToken)
    {
        var started = clock.GetTimestamp();
        using var deadline = followCanonicalWww ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken) : null;
        deadline?.CancelAfter(Timeout);
        var probeToken = deadline?.Token ?? cancellationToken;

        try
        {
            Uri canonicalUrl;
            using (var response = await GetHeadersAsync(url, probeToken))
            {
                if (!followCanonicalWww || CanonicalWwwLocation(url, response) is not { } redirect)
                {
                    return Outcome(response, started);
                }

                canonicalUrl = redirect;
            }

            using var canonical = await GetHeadersAsync(canonicalUrl, probeToken);
            return Outcome(canonical, started);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return CheckOutcome.Failure($"Timed out after {Timeout.TotalSeconds:0} seconds", clock.GetElapsedTime(started));
        }
        catch (HttpRequestException ex)
        {
            // HttpClient wraps errors from the connect callback, so surface the "blocked" reason if that's what happened.
            var message = FindBlocked(ex)?.Message ?? ex.Message;
            return CheckOutcome.Failure(message, clock.GetElapsedTime(started));
        }
    }

    private async Task<HttpResponseMessage> GetHeadersAsync(Uri url, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        // Limit both requests to the status line and headers.
        return await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    private CheckOutcome Outcome(HttpResponseMessage response, long started)
    {
        var elapsed = clock.GetElapsedTime(started);
        var statusCode = (int)response.StatusCode;
        return response.IsSuccessStatusCode
            ? CheckOutcome.Success(statusCode, elapsed)
            : CheckOutcome.Failure($"HTTP {statusCode} {response.ReasonPhrase}".TrimEnd(), elapsed, statusCode);
    }

    private static Uri? CanonicalWwwLocation(Uri url, HttpResponseMessage response)
    {
        if (response.StatusCode is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Found
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            || !url.IsAbsoluteUri || !url.IsDefaultPort || url.UserInfo.Length != 0
            || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps)
            || url.HostNameType != UriHostNameType.Dns
            || response.Headers.Location is not { } location
            || !Uri.TryCreate(url, location, out var target)
            || target.Scheme != url.Scheme || !target.IsDefaultPort || target.UserInfo.Length != 0
            || target.HostNameType != UriHostNameType.Dns || target.PathAndQuery != url.PathAndQuery)
        {
            return null;
        }

        var host = url.IdnHost.TrimEnd('.');
        return !host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
            && target.IdnHost.TrimEnd('.').Equals($"www.{host}", StringComparison.OrdinalIgnoreCase)
            ? target
            : null;
    }

    private static BlockedAddressException? FindBlocked(Exception? exception)
    {
        for (; exception is not null; exception = exception.InnerException)
        {
            if (exception is BlockedAddressException blocked)
            {
                return blocked;
            }
        }

        return null;
    }
}
