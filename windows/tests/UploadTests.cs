using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace FiveDIIIRemote.Tests;

public sealed class UploadTests : IDisposable
{
    sealed class NoSecrets(string value = "secret-value") : ISecrets
    {
        public string Get(UploadDestination d) => value;
        public void Set(UploadDestination d, string v) { }
    }

    readonly string folder = Directory.CreateTempSubdirectory("5d-").FullName;
    readonly string photo;
    readonly byte[] content = RandomNumberGenerator.GetBytes(300_000);

    public UploadTests() => File.WriteAllBytes(photo = Path.Combine(folder, "IMG_1.CR2"), content);
    public void Dispose() => Directory.Delete(folder, true);

    static async Task<(string Text, bool Failed)> Send(UploadSettings settings, string file)
    {
        var uploader = new Uploader(() => settings, new NoSecrets());
        (string, bool) last = default;
        uploader.Status += (text, failed) => last = (text, failed);
        await uploader.Upload([file]);
        Assert.False(uploader.IsBusy);
        return last;
    }

    // --- Settings ---

    [Fact]
    public void SettingsSurviveSavingAndNeverHoldSecrets()
    {
        var file = Path.Combine(folder, "sub", "uploads.json");
        var s = new UploadSettings(); s.S3.Bucket = "b"; s.S3.AccessKeyId = "id"; s.Ftp.Tls = false; s.Ftp.Port = 2121;
        s.Save(file);
        var text = File.ReadAllText(file);
        Assert.Contains("\"access_key_id\": \"id\"", text);
        Assert.Contains("\"remote_dir\"", text);
        Assert.DoesNotContain("secret", text); Assert.DoesNotContain("password", text);
        var back = UploadSettings.Load(file);
        Assert.Equal(("b", 2121, false), (back.S3.Bucket, back.Ftp.Port, back.Ftp.Tls));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{ broken")]
    [InlineData("{ \"ftp\": null }")]
    public void MissingOrDamagedSettingsGiveDefaults(string? text)
    {
        var file = Path.Combine(folder, "x.json");
        if (text is not null) File.WriteAllText(file, text);
        var s = UploadSettings.Load(file);
        Assert.True(s.Ftp.Tls); Assert.Equal(21, s.Ftp.Port); Assert.Empty(s.Enabled());
    }

    [Theory]
    [InlineData("", "IMG_1.CR2")]
    [InlineData("/a/b/", "a/b/IMG_1.CR2")]
    public void RemoteNames(string prefix, string expected) => Assert.Equal(expected, UploadSettings.RemoteName(prefix, photo));

    [Fact]
    public void SecretsGoToCredentialManagerAndBack()
    {
        var secrets = new WindowsSecrets($"5D III Remote test {Guid.NewGuid():N}");
        Assert.Equal("", secrets.Get(UploadDestination.Ftp));
        secrets.Set(UploadDestination.Ftp, "pässwörd ✓");
        Assert.Equal("pässwörd ✓", secrets.Get(UploadDestination.Ftp));
        Assert.Equal("", secrets.Get(UploadDestination.S3));
        secrets.Set(UploadDestination.Ftp, "");
        Assert.Equal("", secrets.Get(UploadDestination.Ftp));
    }

    // --- Several destinations ---

    sealed class StubClient(bool works) : IUploadClient
    {
        public Task<string> Test(CancellationToken stop) => Task.FromResult("ok");
        public Task Upload(string file, CancellationToken stop) =>
            works ? Task.CompletedTask : throw new UploadException("wrong username or password");
    }

    [Fact]
    public async Task OneFailureDoesNotStopTheOthers()
    {
        var s = new UploadSettings { S3 = { Enabled = true, Bucket = "b" }, Ftp = { Enabled = true, Host = "h" } };
        var uploader = new Uploader(() => s, new NoSecrets(), (d, _, _) => new StubClient(d == UploadDestination.Ftp));
        (string, bool) last = default;
        uploader.Status += (t, f) => last = (t, f);
        await uploader.Upload([photo]);
        Assert.Equal(("IMG_1.CR2: Amazon S3 failed (wrong username or password); FTP ✓", true), last);
    }

    // --- S3 ---

    [Fact]
    public async Task S3PutsTheWholeFile()
    {
        using var server = new HttpServer();
        server.Handle = r => { server.Files[r.Path] = r.Body; return (200, ""); };
        var (text, failed) = await Send(S3(server), photo);
        Assert.False(failed, text);
        Assert.Equal("IMG_1.CR2: Amazon S3 ✓", text);
        Assert.Equal(content, server.Files["/pics/trip/IMG_1.CR2"]);
    }

    [Theory]
    [InlineData(403, "SignatureDoesNotMatch", "the secret access key is wrong")]
    [InlineData(403, "InvalidAccessKeyId", "the access key ID is not valid")]
    [InlineData(404, "NoSuchBucket", "bucket not found")]
    public async Task S3ErrorsInPlainWords(int code, string error, string expected)
    {
        using var server = new HttpServer { Handle = _ => (code, $"<Error><Code>{error}</Code><Message>m</Message></Error>") };
        var (text, failed) = await Send(S3(server), photo);
        Assert.True(failed);
        Assert.Equal($"IMG_1.CR2: Amazon S3 failed ({expected})", text);
    }

    [Fact]
    public async Task S3TestChecksTheBucket()
    {
        using var server = new HttpServer { Handle = r => (r.Path.TrimEnd('/') == "/pics" ? 200 : 404, "") };
        var uploader = new Uploader(() => new(), new NoSecrets());
        Assert.Contains("pics", await uploader.Test(UploadDestination.S3, S3(server), "s"));
        var wrong = S3(server); wrong.S3.Bucket = "other";
        var error = await Assert.ThrowsAsync<UploadException>(() => uploader.Test(UploadDestination.S3, wrong, "s"));
        Assert.Equal("bucket not found", error.Message);
    }

    static UploadSettings S3(HttpServer server) => new()
    {
        S3 = { Enabled = true, Bucket = "pics", Prefix = "trip/", AccessKeyId = "id", EndpointUrl = server.Url },
    };

    // --- Google Cloud Storage ---

    [Fact]
    public async Task GcsUploadsTheWholeFile()
    {
        using var server = new HttpServer();
        var asked = new ConcurrentQueue<string>();
        server.Handle = r =>
        {
            asked.Enqueue(r.Path + r.Query);
            if (r.Method == "GET") return (200, """{"kind":"storage#objects"}""");
            if (r.Method == "POST") { r.Reply.Headers["Location"] = $"{server.Url}/session"; server.Files["meta"] = r.Body; return (200, ""); }
            server.Files["data"] = r.Body;
            return (200, """{"name":"x"}""");
        };
        Environment.SetEnvironmentVariable("STORAGE_TEST_SERVER", server.Url);
        try
        {
            var s = new UploadSettings { Gcs = { Enabled = true, Bucket = "pics", Prefix = "trip" } };
            Assert.Contains("pics", await new Uploader(() => s, new NoSecrets()).Test(UploadDestination.Gcs, s, ""));
            var (text, failed) = await Send(s, photo);
            Assert.False(failed, text);
            Assert.Contains(asked, a => a.Contains("/b/pics/o"));
            Assert.Contains("trip/IMG_1.CR2", Encoding.UTF8.GetString(server.Files["meta"]));
            Assert.Equal(content, server.Files["data"]);

            server.Handle = _ => (404, """{"error":{"code":404,"message":"nope"}}""");
            Assert.Equal("IMG_1.CR2: Google Cloud Storage failed (bucket not found)", (await Send(s, photo)).Text);
        }
        finally { Environment.SetEnvironmentVariable("STORAGE_TEST_SERVER", null); }
    }

    [Fact]
    public async Task GcsWrongKeyFile()
    {
        var s = new UploadSettings { Gcs = { Enabled = true, Bucket = "pics", CredentialsFile = photo } };
        Assert.Contains("not a Google service account key", (await Send(s, photo)).Text);
    }

    // --- FTP ---

    static UploadSettings Ftp(FtpServer server, string dir, bool tls = false) => new()
    {
        Ftp = { Enabled = true, Host = "127.0.0.1", Port = server.Port, Username = "me", RemoteDir = dir, Tls = tls },
    };

    [Theory]
    [InlineData("new/deep", "/home/me/new/deep/IMG_1.CR2")]
    [InlineData("/root", "/root/IMG_1.CR2")]
    [InlineData("", "/home/me/IMG_1.CR2")]
    public async Task FtpCreatesFoldersAndSendsTheWholeFile(string dir, string expected)
    {
        using var server = new FtpServer("secret-value");
        var (text, failed) = await Send(Ftp(server, dir), photo);
        Assert.False(failed, $"{text}: {string.Join(", ", server.Commands)}");
        Assert.Equal(expected, Assert.Single(server.Files.Keys));
        Assert.Equal(content, server.Files[expected]);
    }

    [Fact]
    public async Task FtpTestMentionsAMissingFolder()
    {
        using var server = new FtpServer("secret-value");
        var uploader = new Uploader(() => new(), new NoSecrets());
        Assert.Contains("not there yet", await uploader.Test(UploadDestination.Ftp, Ftp(server, "nowhere"), "secret-value"));
        Assert.DoesNotContain("not there", await uploader.Test(UploadDestination.Ftp, Ftp(server, "/home"), "secret-value"));
    }

    [Fact]
    public async Task FtpWrongPassword()
    {
        using var server = new FtpServer("another one");
        Assert.Equal("IMG_1.CR2: FTP failed (wrong username or password)", (await Send(Ftp(server, ""), photo)).Text);
    }

    [Fact]
    public async Task FtpsRefusesAnUntrustedCertificateBeforeSendingThePassword()
    {
        using var server = new FtpServer("secret-value");
        Assert.Equal("IMG_1.CR2: FTP failed (the server's security certificate could not be verified)",
            (await Send(Ftp(server, "", tls: true), photo)).Text);
        Assert.DoesNotContain(server.Commands, c => c.StartsWith("PASS"));
        Assert.Empty(server.Files);
    }

    [Fact]
    public async Task FtpsNeverFallsBackToPlainFtp()
    {
        using var server = new FtpServer("secret-value", offersTls: false);
        Assert.Equal("IMG_1.CR2: FTP failed (the server does not support encrypted FTP (FTPS))",
            (await Send(Ftp(server, "", tls: true), photo)).Text);
        Assert.DoesNotContain(server.Commands, c => c.StartsWith("PASS"));
    }

    [Fact]
    public async Task FtpServerThatIsNotThere()
    {
        int port;
        using (var server = new FtpServer("")) port = server.Port;
        var s = new UploadSettings { Ftp = { Enabled = true, Host = "127.0.0.1", Port = port } };
        Assert.Equal("IMG_1.CR2: FTP failed (could not reach the server)", (await Send(s, photo)).Text);
    }
}

/// <summary>A small web server on this PC that stands in for S3 and Google.</summary>
sealed class HttpServer : IDisposable
{
    public sealed record Request(string Method, string Path, string Query, byte[] Body, HttpListenerResponse Reply);

    readonly HttpListener listener = new();
    public string Url { get; }
    public Func<Request, (int Code, string Body)> Handle = _ => (200, "");
    public ConcurrentDictionary<string, byte[]> Files { get; } = new();

    public HttpServer()
    {
        using (var probe = new TcpListener(IPAddress.Loopback, 0)) { probe.Start(); Url = $"http://localhost:{((IPEndPoint)probe.LocalEndpoint).Port}"; }
        listener.Prefixes.Add(Url + "/");
        listener.Start();
        _ = Task.Run(Serve);
    }

    async Task Serve()
    {
        while (listener.IsListening)
        {
            HttpListenerContext c;
            try { c = await listener.GetContextAsync(); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { return; }
            using var body = new MemoryStream();
            await c.Request.InputStream.CopyToAsync(body);
            var bytes = body.ToArray();
            if (c.Request.Headers["Content-Encoding"] == "gzip")
            {
                using var plain = new MemoryStream();
                using (var zip = new System.IO.Compression.GZipStream(new MemoryStream(bytes), System.IO.Compression.CompressionMode.Decompress)) zip.CopyTo(plain);
                bytes = plain.ToArray();
            }
            if (c.Request.Headers["x-amz-content-sha256"]?.StartsWith("STREAMING") == true) bytes = Unchunk(bytes);
            var (code, text) = Handle(new(c.Request.HttpMethod, c.Request.Url!.AbsolutePath, c.Request.Url.Query, bytes, c.Response));
            c.Response.StatusCode = code;
            if (text.StartsWith('{')) c.Response.ContentType = "application/json";
            if (c.Request.HttpMethod != "HEAD") await c.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(text));
            c.Response.Close();
        }
    }

    /// <summary>Amazon signs uploads in pieces: "hex size;signature", the data, and so on.</summary>
    static byte[] Unchunk(byte[] data)
    {
        var result = new MemoryStream();
        for (var at = 0; ;)
        {
            var line = Encoding.ASCII.GetString(data, at, data.AsSpan(at).IndexOf("\r\n"u8));
            at += line.Length + 2;
            var size = Convert.ToInt32(line.Split(';')[0], 16);
            if (size == 0) return result.ToArray();
            result.Write(data, at, size);
            at += size + 2;
        }
    }

    public void Dispose() => listener.Close();
}

/// <summary>A small FTP server on this PC. Its TLS certificate is self-signed, so nobody should trust it.</summary>
sealed class FtpServer : IDisposable
{
    readonly TcpListener listener = new(IPAddress.Loopback, 0);
    readonly string password;
    readonly bool offersTls;
    readonly ConcurrentDictionary<string, bool> folders = new() { ["/"] = true, ["/home"] = true, ["/home/me"] = true };
    public int Port { get; }
    public ConcurrentDictionary<string, byte[]> Files { get; } = new();
    public ConcurrentQueue<string> Commands { get; } = new();

    public FtpServer(string password, bool offersTls = true)
    {
        (this.password, this.offersTls) = (password, offersTls);
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = Task.Run(async () =>
        {
            try { while (true) { var client = await listener.AcceptTcpClientAsync(); _ = Task.Run(() => Serve(client)); } }
            catch (Exception e) when (e is SocketException or ObjectDisposedException) { }
        });
    }

    async Task Serve(TcpClient client)
    {
        using var _ = client;
        Stream stream = client.GetStream();
        var folder = "/home/me";
        TcpListener? data = null;
        string Full(string name) => name.StartsWith('/') ? name : $"{folder.TrimEnd('/')}/{name}";
        Task Say(string text) => stream.WriteAsync(Encoding.UTF8.GetBytes(text + "\r\n")).AsTask();
        try
        {
            await Say("220 ready");
            while (await Line(stream) is { } line)
            {
                Commands.Enqueue(line);
                var split = line.Split(' ', 2);
                var (verb, rest) = (split[0].ToUpperInvariant(), split.Length > 1 ? split[1] : "");
                switch (verb)
                {
                    case "AUTH" when offersTls:
                        await Say("234 ok");
                        var tls = new SslStream(stream);
                        await tls.AuthenticateAsServerAsync(Certificate());
                        stream = tls;
                        break;
                    case "USER": await Say("331 password"); break;
                    case "PASS": await Say(rest == password ? "230 welcome" : "530 Login incorrect"); break;
                    case "PWD": await Say($"257 \"{folder}\""); break;
                    case "CWD" when folders.ContainsKey(Full(rest).TrimEnd('/') is { Length: > 0 } f ? f : "/"): folder = Full(rest); await Say("250 ok"); break;
                    case "CWD": await Say("550 no such folder"); break;
                    case "MKD":
                        var parent = Full(rest).TrimEnd('/'); parent = parent[..Math.Max(parent.LastIndexOf('/'), 0)];
                        if (parent.Length > 0 && !folders.ContainsKey(parent)) { await Say("550 no parent"); break; }
                        folders[Full(rest).TrimEnd('/')] = true; await Say($"257 \"{Full(rest)}\""); break;
                    case "TYPE" or "OPTS" or "NOOP": await Say("200 ok"); break;
                    case "EPSV":
                        data = new(IPAddress.Loopback, 0); data.Start();
                        await Say($"229 ok (|||{((IPEndPoint)data.LocalEndpoint).Port}|)"); break;
                    case "PASV":
                        data = new(IPAddress.Loopback, 0); data.Start();
                        var port = ((IPEndPoint)data.LocalEndpoint).Port;
                        await Say($"227 ok (127,0,0,1,{port / 256},{port % 256})"); break;
                    case "STOR":
                        await Say("150 go");
                        using (var connection = await data!.AcceptTcpClientAsync())
                        using (var body = new MemoryStream()) { await connection.GetStream().CopyToAsync(body); Files[Full(rest)] = body.ToArray(); }
                        data.Stop();
                        await Say("226 done"); break;
                    case "SIZE" when Files.TryGetValue(Full(rest), out var file): await Say($"213 {file.Length}"); break;
                    case "SIZE": await Say("550 no such file"); break;
                    case "QUIT": await Say("221 bye"); return;
                    default: await Say("502 not supported"); break;
                }
            }
        }
        catch (Exception e) when (e is IOException or System.Security.Authentication.AuthenticationException or ObjectDisposedException) { }
    }

    static async Task<string?> Line(Stream stream)
    {
        var line = new List<byte>(); var one = new byte[1];
        while (await stream.ReadAsync(one) == 1)
        {
            if (one[0] == '\n') return Encoding.UTF8.GetString([.. line]).TrimEnd('\r');
            line.Add(one[0]);
        }
        return null;
    }

    static X509Certificate2 Certificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var made = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
    }

    public void Dispose() => listener.Stop();
}
