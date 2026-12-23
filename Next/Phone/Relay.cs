using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;

namespace Yug;

// The online link: a small relay with a fixed address (Vercel now, any Node server later) holds what
// the phone sends. This PC fetches it, answers it with the local Portal and posts the reply back, so
// no port is opened here. Pairing and passkeys are still checked on this PC, not by the relay.
public sealed class Relay : IAsyncDisposable
{
    public const string Login = "relay";

    sealed record Job(string Id, string Path, string Body, string Cookie, string Agent, string Origin);
    sealed record Reply(string Id, int Status, string Body, string Cookie);
    readonly HttpClient online, local;
    readonly CancellationTokenSource stop = new();
    readonly Task loop;
    long busyUntil = Environment.TickCount64 + 300000;

    public Relay(Uri address, string key, string portal, HttpMessageHandler? test = null)
    {
        online = new(test ?? new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = address, Timeout = TimeSpan.FromSeconds(20) };
        online.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        local = new(new HttpClientHandler { UseCookies = false, UseProxy = false }) { BaseAddress = new Uri(portal), Timeout = TimeSpan.FromMinutes(5) };
        loop = Task.Run(Loop);
    }

    // One try, so a wrong address or key is reported when phone access is turned on.
    public static async Task Check(Uri address, string key, CancellationToken token)
    {
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };
        using var ask = new HttpRequestMessage(HttpMethod.Post, new Uri(address, "pc/pull")) { Content = JsonContent.Create(new { }) };
        ask.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var answer = await http.SendAsync(ask, token);
        if (answer.StatusCode == HttpStatusCode.Unauthorized) throw new InvalidOperationException("The online link refused this PC’s key. Run Relay\\Setup.ps1 again.");
        if (!answer.IsSuccessStatusCode) throw new InvalidOperationException($"The online link isn’t ready ({(int)answer.StatusCode}). Check that its database is connected, then try again.");
    }

    async Task Loop()
    {
        int failures = 0;
        while (!stop.IsCancellationRequested)
        {
            // Quick while the phone is in use, slower otherwise, to stay inside the free limits.
            var pause = TimeSpan.FromMilliseconds(Environment.TickCount64 < busyUntil ? 1000 : 10000);
            try
            {
                using var answer = await online.PostAsJsonAsync("pc/pull", new { }, stop.Token);
                answer.EnsureSuccessStatusCode();
                var jobs = await answer.Content.ReadFromJsonAsync<Job[]>(stop.Token) ?? [];
                failures = 0;
                if (jobs.Length > 0) { busyUntil = Environment.TickCount64 + 300000; pause = TimeSpan.FromMilliseconds(300); }
                foreach (var job in jobs) _ = Answer(job);
            }
            catch (Exception) when (!stop.IsCancellationRequested) { pause = TimeSpan.FromSeconds(Math.Min(30, 2 << Math.Min(failures++, 4))); }
            catch (OperationCanceledException) { return; }
            try { await Task.Delay(pause, stop.Token); } catch (OperationCanceledException) { return; }
        }
    }

    async Task Answer(Job job)
    {
        try
        {
            Reply reply;
            try
            {
                using var ask = new HttpRequestMessage(HttpMethod.Post, job.Path) { Content = new StringContent(job.Body, Encoding.UTF8, "application/json") };
                ask.Headers.Add("Tailscale-User-Login", Login);
                ask.Headers.TryAddWithoutValidation("Origin", job.Origin);
                ask.Headers.TryAddWithoutValidation("User-Agent", job.Agent);
                if (job.Cookie.Length > 0) ask.Headers.TryAddWithoutValidation("Cookie", job.Cookie);
                using var got = await local.SendAsync(ask, stop.Token);
                reply = new(job.Id, (int)got.StatusCode, await got.Content.ReadAsStringAsync(stop.Token), got.Headers.TryGetValues("Set-Cookie", out var set) ? set.First() : "");
            }
            catch (HttpRequestException) { reply = new(job.Id, 502, "", ""); }
            using var sent = await online.PostAsJsonAsync("pc/reply", reply, stop.Token);
        }
        catch (Exception) { /* The phone shows a time-out; a finished result stays ready for it. */ }
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        await loop.ConfigureAwait(false);
        online.Dispose(); local.Dispose();
    }
}
