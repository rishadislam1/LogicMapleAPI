# Retail payment testing

Use an isolated development database with synthetic accounts. Simulated access is durable. Never share that database with production. Apply Commerce RetailPayments and Notifications OrderReceipts before starting the API. Production and unconfigured hosts disable payment commands.

In Development or Testing set Payments__Mode to simulator for deterministic outcomes, or ssl-sandbox for the [SSLCOMMERZ v4 hosted checkout, validation, query and refund APIs](https://developer.sslcommerz.com/doc/v4/). The latter requires merchant sandbox credentials Payments__StoreId and Payments__Password in a secret store and a public HTTPS Payments__PublicOrigin without a path. Restrict outbound calls to the sandbox. Disable query-string logging in upstream proxies and tracing because validation uses merchant credentials. The hosted BDT page controls which merchant methods appear. No wallet or card availability is asserted locally.

The public origin must forward /api/payments/ssl/* to /payments/ssl/* on the API. A browser return only redirects to the private receipt. IPN supplies a validation identifier. The server checks the provider record against the order before granting access. Unconfirmed transactions can be queried from the receipt. Never infer payment from the browser or manually edit grants.

Under /admin/commerce open an invoice to reconcile or review buyer requests. Leave scope at full balance or select a line and optional amount. A partial credit preserves that line until fully refunded. Check pending refunds against the provider before treating them as final. After an ambiguous timeout verify the merchant record before retrying with the original reference. Disputes are recorded manually from merchant evidence. Opening suspends this order's grants. Won restores eligible grants and lost withdraws them. Independent purchases remain valid.

The development API relays committed receipt events to the account inbox. Inspect undelivered outbox entries after eight failed attempts and resolve the cause before replaying with the same message identity. No external mail or live payment is sent.
