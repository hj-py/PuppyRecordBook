using System;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

internal static class GoogleEmulatorTest
{
    internal static void Run(string directory)
    {
        try
        {
            using var configuration = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "test-config.json")));
            var config = FirebaseConfig.Parse(configuration.RootElement.GetProperty("firebaseConfig").GetRawText());
            if (config.ProjectId != "demo-puppy-auth") throw new InvalidOperationException("Only the local synthetic demo project is allowed.");
            var code = configuration.RootElement.GetProperty("code").GetString()!;
            var expectedBook = configuration.RootElement.TryGetProperty("expectedBookCode", out var expected) ? expected.GetString() : code;
            using var handler = new EmulatorHandler(); using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            var credential = new DesktopGoogleSignIn(http, url => File.WriteAllText(Path.Combine(directory, "request-url.txt"), url))
                .Run(config, code, _ => {}, cancellation.Token).GetAwaiter().GetResult();
            if (credential.BookCode != expectedBook) throw new InvalidOperationException("Google discovery returned a different book.");
            var vault = new FirebaseCredentialVault(Path.Combine(directory, "synthetic-vault"));
            var session = new FirebaseTokenSession(http, vault: vault);
            session.UseGoogleCredential(config, credential);
            var restarted = new FirebaseTokenSession(http, vault: vault);
            var restored = restarted.GetToken(config).GetAwaiter().GetResult();
            if (!restarted.IsGoogle || restarted.UserId != credential.UserId || string.IsNullOrEmpty(restored)) throw new InvalidOperationException("Restored Google session did not match.");
            Console.WriteLine("Native/browser Google pairing, Firebase identity verification and protected session restart passed. Synthetic emulator only.");
        }
        catch (Exception error) { Console.WriteLine("Google emulator test failed: " + error.Message); Environment.ExitCode = 1; }
    }
    sealed class EmulatorHandler : DelegatingHandler
    {
        internal EmulatorHandler() : base(new HttpClientHandler()) {}
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            var uri = request.RequestUri!;
            if (uri.Host == "firestore.googleapis.com") request.RequestUri = new Uri("http://127.0.0.1:8089" + uri.PathAndQuery);
            else if (uri.Host == "identitytoolkit.googleapis.com" || uri.Host == "securetoken.googleapis.com") request.RequestUri = new Uri("http://127.0.0.1:9099/" + uri.Host + uri.PathAndQuery);
            else throw new InvalidOperationException("The emulator test tried to contact an unexpected service.");
            return base.SendAsync(request, cancellation);
        }
    }
}
