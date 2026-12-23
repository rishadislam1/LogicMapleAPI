using System.Globalization;
using System.Text.Json;
using LogicMaple.Modules.Commerce.Application;

namespace LogicMaple.Modules.Commerce.Infrastructure;

public sealed class LocalGateway : IPaymentGateway
{
    public string Name => "simulator";
    public Task<GatewaySession> Start(GatewayOrder order, CancellationToken ct) =>
        Task.FromResult(new GatewaySession(order.Transaction, null));
    public Task<GatewayResult> Verify(GatewayOrder order, string? validation, string? simulatorState, CancellationToken ct)
    {
        var state = simulatorState ?? "pending";
        return Task.FromResult(new GatewayResult(state, order.Transaction, state == "paid" ? "local-" + order.Transaction : null,
            order.Amount, order.Currency));
    }
    public Task<RefundResult> Refund(GatewayOrder order, string bank, string request, decimal amount, string? reference, CancellationToken ct) =>
        Task.FromResult(new RefundResult(request, "refunded"));
}

public sealed class DisabledGateway : IPaymentGateway
{
    public string Name => "disabled";
    public Task<GatewaySession> Start(GatewayOrder order, CancellationToken ct) => throw new GatewayUnavailable();
    public Task<GatewayResult> Verify(GatewayOrder order, string? validation, string? simulatorState, CancellationToken ct) => throw new GatewayUnavailable();
    public Task<RefundResult> Refund(GatewayOrder order, string bank, string request, decimal amount, string? reference, CancellationToken ct) =>
        throw new GatewayUnavailable();
}

public sealed class SslSandbox(HttpClient client, string store, string password, Uri origin) : IPaymentGateway
{
    public string Name => "ssl-sandbox";
    const string Host = "https://sandbox.sslcommerz.com/";
    const string Merchant = "validator/api/merchantTransIDvalidationAPI.php";
    static string Field(JsonElement json, string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var x) ? x.ToString() : "";
    static string Money(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);

    async Task<JsonElement> Call(string path, Dictionary<string, string> values, CancellationToken ct, bool post = false)
    {
        values["store_id"] = store;
        values["store_passwd"] = password;
        values["format"] = "json";
        try
        {
            using var form = new FormUrlEncodedContent(values);
            using var response = post ? await client.PostAsync(Host + path, form, ct) :
                await client.GetAsync(Host + path + "?" + await form.ReadAsStringAsync(ct), ct);
            if (!response.IsSuccessStatusCode) throw new GatewayUnavailable();
            using var data = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            return data.RootElement.Clone();
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        { throw new GatewayUnavailable(); }
    }

    public async Task<GatewaySession> Start(GatewayOrder order, CancellationToken ct)
    {
        if (order.Currency != "BDT" || order.Amount is < 10 or > 500000) throw new ArgumentException("Sandbox requires BDT within its supported range.");
        var callback = new Uri(origin, $"/api/payments/ssl/return/{order.Id}").AbsoluteUri;
        var data = await Call("gwprocess/v4/api.php", new()
        {
            ["tran_id"] = order.Transaction,
            ["total_amount"] = Money(order.Amount),
            ["currency"] = order.Currency,
            ["success_url"] = callback,
            ["fail_url"] = callback,
            ["cancel_url"] = callback,
            ["ipn_url"] = new Uri(origin, $"/api/payments/ssl/ipn/{order.Id}").AbsoluteUri,
            ["cus_name"] = "Sandbox Buyer",
            ["cus_email"] = "buyer@example.test",
            ["cus_phone"] = "01711111111",
            ["cus_add1"] = "Sandbox",
            ["cus_city"] = "Dhaka",
            ["cus_country"] = "Bangladesh",
            ["shipping_method"] = "NO",
            ["product_name"] = "Digital purchase",
            ["product_category"] = "Digital",
            ["product_profile"] = "non-physical-goods"
        }, ct, true);
        var session = Field(data, "sessionkey");
        if (Field(data, "status") != "SUCCESS" || session.Length == 0 ||
            !Uri.TryCreate(Field(data, "GatewayPageURL"), UriKind.Absolute, out var url) ||
            url.Scheme != "https" || url.Host != "sandbox.sslcommerz.com" || !url.IsDefaultPort || url.UserInfo.Length > 0)
            throw new GatewayUnavailable();
        return new(session, url.AbsoluteUri);
    }

    public async Task<GatewayResult> Verify(GatewayOrder order, string? validation, string? simulatorState, CancellationToken ct)
    {
        if (validation == null)
        {
            var query = await Call(Merchant, new() { ["tran_id"] = order.Transaction, ["v"] = "1" }, ct);
            if (Field(query, "APIConnect") != "DONE" || !query.TryGetProperty("element", out var items) ||
                items.ValueKind != JsonValueKind.Array) throw new GatewayUnavailable();
            var state = "pending";
            foreach (var item in items.EnumerateArray().Where(x => Field(x, "tran_id") == order.Transaction))
            {
                var status = Field(item, "status");
                if (status is "VALID" or "VALIDATED") { validation = Field(item, "val_id"); break; }
                if (status == "FAILED") state = "failed";
                if (status is "CANCELLED" or "CANCELED") state = "cancelled";
            }
            if (validation == null) return new(state, order.Transaction, null, order.Amount, order.Currency);
        }
        if (string.IsNullOrWhiteSpace(validation) || validation.Length > 80) throw new VerificationFailed();
        var data = await Call("validator/api/validationserverAPI.php", new() { ["val_id"] = validation }, ct);
        if (Field(data, "status") is not ("VALID" or "VALIDATED") || Field(data, "risk_level") != "0" ||
            Field(data, "tran_id") != order.Transaction || Field(data, "currency") != order.Currency ||
            !decimal.TryParse(Field(data, "amount"), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount) ||
            amount != order.Amount || string.IsNullOrWhiteSpace(Field(data, "bank_tran_id"))) throw new VerificationFailed();
        return new("paid", order.Transaction, Field(data, "bank_tran_id"), amount, order.Currency);
    }

    public async Task<RefundResult> Refund(GatewayOrder order, string bank, string request, decimal amount, string? reference, CancellationToken ct)
    {
        if (reference == null)
        {
            var data = await Call(Merchant, new()
            {
                ["bank_tran_id"] = bank,
                ["refund_trans_id"] = request,
                ["refund_amount"] = Money(amount),
                ["refund_remarks"] = "Retail adjustment",
                ["v"] = "1"
            }, ct);
            if (Field(data, "APIConnect") != "DONE" || Field(data, "status") is not ("success" or "processing") ||
                string.IsNullOrWhiteSpace(Field(data, "refund_ref_id"))) throw new GatewayUnavailable();
            return new(Field(data, "refund_ref_id"), "processing");
        }
        var result = await Call(Merchant, new() { ["refund_ref_id"] = reference }, ct);
        if (Field(result, "APIConnect") != "DONE" || Field(result, "refund_ref_id") != reference ||
            Field(result, "bank_tran_id") != bank || Field(result, "tran_id") != order.Transaction)
            throw new VerificationFailed();
        return new(reference, Field(result, "status") switch
        {
            "refunded" => "refunded",
            "cancelled" => "cancelled",
            _ => "processing"
        });
    }
}
