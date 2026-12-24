using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

[TestClass]
public class ApiTests
{
    readonly string file = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.db");
    string Connection => $"Data Source={file};Pooling=False;Foreign Keys=True";
    WebApplicationFactory<Program> server = null!;
    HttpClient client = null!;
    readonly DateOnly today = DateOnly.FromDateTime(DateTime.UtcNow);
    const string Subs = "/api/subscriptions";
    const string Register = "/api/auth/register", Login = "/api/auth/login";

    [TestInitialize]
    public void Start()
    {
        server = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.UseSetting("Logging:EventLog:LogLevel:Default", "None");
            b.UseSetting("ConnectionStrings:DefaultConnection", Connection);
            b.UseSetting("Jwt:Key", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        });
        client = server.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
    }

    [TestCleanup]
    public void Stop()
    {
        client?.Dispose();
        server?.Dispose();
        File.Delete(file);
    }

    async Task<JsonNode> Call(string method, string path, int status, object? body = null)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (body != null) request.Content = JsonContent.Create(body);
        using var response = await client.SendAsync(request);
        Assert.AreEqual(status, (int)response.StatusCode, $"{method} {path}");
        var raw = await response.Content.ReadAsStringAsync();
        if (status == 204)
        {
            Assert.AreEqual("", raw);
            return new JsonObject();
        }
        var result = JsonNode.Parse(raw)!;
        if (status >= 400) Assert.IsFalse(string.IsNullOrWhiteSpace((string?)result["message"]));
        return result;
    }

    async Task Authorize(string email = "a@example.org")
    {
        var account = new { email, password = "TestOnly123" };
        var user = await Call("POST", Register, 201, account);
        Assert.IsNull(user["passwordHash"]);
        var login = await Call("POST", Login, 200, account);
        Assert.AreEqual(3600, (int)login["expiresIn"]!);
        client.DefaultRequestHeaders.Authorization = new("Bearer", (string)login["accessToken"]!);
    }

    object Input(decimal amount = 12.34m, string period = "monthly", DateOnly? date = null,
        string category = "education") =>
        new { name = " Courses ", category, amount, period, nextPaymentDate = date ?? today };
    object Payment => new { dueDate = today, paidOn = today };
    string Report => $"/api/reports/expenses?from={today:yyyy-MM-dd}&to={today:yyyy-MM-dd}";
    async Task<string> Create(object? input = null)
    {
        var item = await Call("POST", Subs, 201, input ?? Input());
        Assert.AreEqual("Courses", (string?)item["name"]);
        Assert.IsTrue((bool)item["isActive"]!);
        return $"{Subs}/{item["id"]}";
    }

    [TestMethod]
    public async Task Authentication()
    {
        await Call("GET", Subs, 401);
        client.DefaultRequestHeaders.Authorization = new("Bearer", "invalid");
        await Call("GET", Report, 401);
        await Authorize();
        var wrong = new { email = " A@EXAMPLE.ORG ", password = "wrongpass" };
        await Call("POST", Register, 409, wrong);
        await Call("POST", Login, 401, wrong);
    }

    [TestMethod]
    public async Task Isolation()
    {
        await Authorize();
        var path = await Create();
        await Call("POST", path + "/payments", 201, Payment);
        await Authorize("b@example.org");
        Assert.AreEqual(0, (await Call("GET", Subs, 200)).AsArray().Count);
        Assert.AreEqual(0m, (decimal)(await Call("GET", Report, 200))["total"]!);
        await Call("GET", path + "/payments", 404);
        await Call("POST", path + "/payments", 404, Payment);
        await Call("PUT", path, 404, Input());
        await Call("DELETE", path, 404);
    }

    [TestMethod]
    public async Task HistorySurvivesChanges()
    {
        await Authorize();
        var path = await Create();
        await Call("POST", path + "/payments", 201, Payment);
        await Call("POST", path + "/payments", 409, Payment);
        await Call("PUT", path, 200, Input(50, category: "other"));
        await Call("DELETE", path, 204);
        await Call("DELETE", path, 204);
        await Call("PUT", path, 409, Input());
        await Call("POST", path + "/payments", 409, Payment);
        Assert.IsFalse((bool)(await Call("GET", Subs, 200))[0]!["isActive"]!);
        var history = (await Call("GET", path + "/payments", 200)).AsArray().Single()!;
        Assert.AreEqual(12.34m, (decimal)history["amount"]!);
        var report = await Call("GET", Report, 200);
        Assert.AreEqual(12.34m, (decimal)report["total"]!);
        var groups = report["byCategory"]!.AsArray();
        CollectionAssert.AreEqual(new[]{"entertainment","education","other"},
            groups.Select(g => (string)g!["category"]!).ToArray());
        CollectionAssert.AreEqual(new[]{0m,12.34m,0m}, groups.Select(g => (decimal)g!["amount"]!).ToArray());
    }

    [TestMethod]
    [DataRow("monthly", "2096-01-31", "2096-02-29")]
    [DataRow("yearly", "2096-02-29", "2097-02-28")]
    public async Task Advance(string period, string dueDate, string expected)
    {
        await Authorize();
        var path = await Create(Input(period: period, date: DateOnly.Parse(dueDate)));
        await Call("POST", path + "/payments", 409, Payment);
        await Call("POST", path + "/payments", 201, new { dueDate, paidOn = today });
        Assert.AreEqual(expected, (string?)(await Call("GET", Subs, 200))[0]!["nextPaymentDate"]);
    }

    [TestMethod]
    public async Task Validation()
    {
        await Authorize();
        foreach (var invalid in new[]{Input(0), Input(1.001m), Input(1000001),
            Input(date: today.AddDays(-1)), Input(period:"weekly"), Input(category:"food")})
            await Call("POST", Subs, 400, invalid);
        await Call("POST", Subs, 400, new { userId = 2 });
        await Call("GET", Report.Replace($"to={today:yyyy-MM-dd}", $"to={today.AddDays(1):yyyy-MM-dd}"), 400);
        var path = await Create();
        await Call("POST", path + "/payments", 400, new { dueDate = today, paidOn = today.AddDays(1) });
    }

    void Sql(string sql)
    {
        using var db = new SqliteConnection(Connection);
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [TestMethod]
    public async Task RollbackOnStorageFailure()
    {
        await Authorize();
        var path = await Create();
        Sql("CREATE TRIGGER fail AFTER UPDATE ON Subscriptions BEGIN SELECT RAISE(ABORT,'test failure'); END;");
        var error = await Call("POST", path + "/payments", 500, Payment);
        Assert.IsFalse(error.ToString().Contains("test failure"));
        Assert.AreEqual(0, (await Call("GET", path + "/payments", 200)).AsArray().Count);
        Assert.AreEqual(today.ToString("yyyy-MM-dd"), (string?)(await Call("GET", Subs, 200))[0]!["nextPaymentDate"]);
        Sql("DROP TRIGGER fail");
        await Call("POST", path + "/payments", 201, Payment);
    }

    [TestMethod]
    public async Task SQLiteEnforcesConstraints()
    {
        await Authorize();
        var path = await Create();
        await Call("POST", path + "/payments", 201, Payment);
        const string insert = "INSERT INTO Payments(SubscriptionId,DueDate,PaidOn,Amount,Category) SELECT ";
        const string fields = ",DueDate,PaidOn,Amount,Category FROM Payments";
        Assert.AreEqual(2067, Assert.ThrowsExactly<SqliteException>(() => Sql(insert+"SubscriptionId"+fields)).SqliteExtendedErrorCode);
        Assert.AreEqual(787, Assert.ThrowsExactly<SqliteException>(() => Sql(insert+"999"+fields)).SqliteExtendedErrorCode);
    }

    [TestMethod]
    public async Task PaidOnBoundaries()
    {
        await Authorize();
        var yesterday = today.AddDays(-1);
        var first = await Create(Input(240.50m, category: "entertainment"));
        var second = await Create(Input(59.50m, category: "other"));
        await Call("POST", first + "/payments", 201, new { dueDate = today, paidOn = yesterday });
        await Call("POST", second + "/payments", 201, Payment);
        async Task<decimal> Total(DateOnly from, DateOnly to)
        {
            var result = await Call("GET", $"/api/reports/expenses?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}", 200);
            return (decimal)result["total"]!;
        }
        Assert.AreEqual(240.50m, await Total(yesterday, yesterday));
        Assert.AreEqual(59.50m, await Total(today, today));
        Assert.AreEqual(300m, await Total(yesterday, today));
        Assert.AreEqual(0m, await Total(yesterday.AddDays(-1), yesterday.AddDays(-1)));
    }

    [TestMethod]
    public async Task ImmutablePaymentFields()
    {
        await Authorize();
        var path = await Create();
        await Call("POST", path + "/payments", 400,
            new { dueDate = today, paidOn = today, amount = 1, category = "other" });
        Assert.AreEqual(0, (await Call("GET", path + "/payments", 200)).AsArray().Count);
        var paid = await Call("POST", path + "/payments", 201, Payment);
        Assert.AreEqual(12.34m, (decimal)paid["amount"]!);
        Assert.AreEqual("education", (string?)paid["category"]);
    }

    [TestMethod]
    public async Task AmountLimitsAndOrdering()
    {
        await Authorize();
        var first = await Create(Input(0.01m));
        var second = await Create(Input(1000000m));
        await Call("DELETE", first, 204);
        var items = (await Call("GET", Subs, 200)).AsArray();
        Assert.AreEqual(2, items.Count);
        Assert.AreEqual(first, $"{Subs}/{items[0]!["id"]}");
        Assert.AreEqual(second, $"{Subs}/{items[1]!["id"]}");
        Assert.AreEqual(0.01m, (decimal)items[0]!["amount"]!);
        Assert.AreEqual(1000000m, (decimal)items[1]!["amount"]!);
        Assert.IsFalse((bool)items[0]!["isActive"]!);
        Assert.IsTrue((bool)items[1]!["isActive"]!);
    }
}
