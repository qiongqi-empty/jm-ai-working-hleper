using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Assistant.Core;

public record NewsItem(long Id, string Title, string Content);
public record HubFile(int Build, string Version, string Filename, long Size, string Sha256, string Url, string Notes, bool Force);
public record HubState(string Id, NewsItem[] News, HubFile? Release, HubFile? Patch);

public sealed class HubClient : IDisposable
{
    public const string Project = "ai-work-assistant";
    private const string Prefix = "/api/v1/" + Project + "/";
    private readonly HttpClient client;
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    public HubClient(Uri? server = null)
    {
        var origin = server ?? new Uri("https://admin.qiongqi.xyz:8443/");
        if (origin.Scheme != Uri.UriSchemeHttps && !(origin.IsLoopback && origin.Scheme == "http"))
            throw new ArgumentException("后台须使用 HTTPS。");
        client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = origin,
            Timeout = TimeSpan.FromSeconds(20),
            MaxResponseContentBufferSize = 4 * 1024 * 1024
        };
    }

    public async Task<HubState> Sync(CancellationToken token)
    {
        using var res = await client.GetAsync(Prefix + "sync?channel=stable", token);
        if (res.StatusCode == HttpStatusCode.NotFound) throw new InvalidDataException("后台尚未启用助手项目，仍可使用本机工作流。");
        res.EnsureSuccessStatusCode();
        var state = JsonSerializer.Deserialize<HubState>(await res.Content.ReadAsByteArrayAsync(token), Options);
        if (state == null || state.Id != Project || state.News.Any(n => n == null))
            throw new InvalidDataException("公告或项目标识无效。");
        return state;
    }

    // A push only invalidates the snapshot. Never take a URL or action from an event.
    public async Task Subscribe(Func<Task> refresh, CancellationToken token)
    {
        using var res = await client.GetAsync(Prefix + "events", HttpCompletionOption.ResponseHeadersRead, token);
        res.EnsureSuccessStatusCode();
        using var reader = new StreamReader(await res.Content.ReadAsStreamAsync(token));
        while (true)
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
            wait.CancelAfter(TimeSpan.FromSeconds(70));
            string? line = await reader.ReadLineAsync(wait.Token);
            if (line == null) return;
            if (line == "event: sync") await refresh();
        }
    }

    public async Task Download(HubFile file, bool patch, Stream output, CancellationToken token)
    {
        if (file.Build < 1 || file.Size < 1 || file.Size > (patch ? WorkflowPack.Limit : 256L * 1024 * 1024) ||
            !Regex.IsMatch(file.Url, @"\A" + Prefix + @"files/[0-9]+\z") ||
            !Regex.IsMatch(file.Sha256, @"\A[a-fA-F0-9]{64}\z") ||
            !file.Filename.EndsWith(patch ? ".json" : ".exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("更新地址、文件类型或大小不正确。");
        using var res = await client.GetAsync(file.Url, HttpCompletionOption.ResponseHeadersRead, token);
        res.EnsureSuccessStatusCode();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var input = await res.Content.ReadAsStreamAsync(token);
        byte[] buffer = new byte[65536];
        long size = 0;
        int count;
        while ((count = await input.ReadAsync(buffer, token)) != 0)
        {
            size += count;
            if (size > file.Size) throw new InvalidDataException("更新文件超出预期大小。");
            hash.AppendData(buffer, 0, count);
            await output.WriteAsync(buffer.AsMemory(0, count), token);
        }
        if (size != file.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("更新文件校验失败，已放弃更新。");
    }

    public void Dispose() => client.Dispose();
}
