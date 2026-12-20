# Oracle backend and Vercel dashboard

The Oracle VM runs the API, WhatsApp engine, PostgreSQL, message workers and HTTPS proxy. Vercel serves the React dashboard and proxies requests under `/api/` to the VM. The browser uses one origin for sign-in and API calls.

## Oracle

1. Create an Always Free–eligible Linux VM in your Oracle home region. Check the console's eligibility label and your tenancy's remaining allowance. Capacity varies, and Oracle can reclaim an idle VM. Back up PostgreSQL, the WhatsApp sessions volume and the encryption keys for webhooks and API keys. [Oracle Always Free resources](https://docs.oracle.com/en-us/iaas/Content/FreeTier/freetier_topic-Always_Free_Resources.htm)
2. Point a DNS hostname you control at the VM's public address. Allow inbound TCP 80 and 443 in OCI and the host firewall. Restrict SSH to your management address. The API binds to loopback on the host. PostgreSQL and the engine stay on the Compose network.
3. Install Docker with Compose, copy this repository to the VM, then configure `.env` as described in the README. Set `GATEWAY_HOST` to the DNS hostname without a scheme and `ENGINE_MODE=real` for phone pairing. Set `GATEWAY_INVITE_CODE` for invite-only signup, or explicitly set `GATEWAY_ALLOW_OPEN_REGISTRATION=true` to accept public signup.
4. Run the following from the repository root. Caddy obtains the certificate and proxies HTTPS to the API.

```sh
docker compose -f docker-compose.yml -f docker-compose.oracle.yml build
docker compose -f docker-compose.yml -f docker-compose.oracle.yml run --rm api migrate-database
docker compose -f docker-compose.yml -f docker-compose.oracle.yml up -d
curl --fail "https://YOUR_GATEWAY_HOST/health"
curl --fail "https://YOUR_GATEWAY_HOST/health/workers"
```

Register your admin account at the HTTPS gateway URL and grant the role with the command below. The same account will work through Vercel.

```sh
docker compose -f docker-compose.yml -f docker-compose.oracle.yml exec api dotnet WhatsAppGateway.Api.dll promote-admin your-email@example.com
```

## Vercel

1. In `dashboard/vercel.json`, replace `gateway.example.org` with the Oracle HTTPS hostname. Keep the `/api/:path*` suffix. This file contains only the public API address. [Vercel external rewrites](https://vercel.com/docs/routing/rewrites)
2. Import the repository into Vercel. Choose **dashboard** as the root directory, **Other** as the framework, **npm ci** for installation, **npm run build** for the build, and **dist** for output. Database and signing secrets belong on Oracle.
3. Deploy and open the assigned HTTPS Vercel URL. Register a developer, pair a test phone, and schedule a message to a consenting test recipient. Sign in separately as the admin and confirm the account appears. Share the Vercel URL after those checks.

Vercel Hobby is for personal, non-commercial use and has usage limits. Check eligibility for the intended public service. [Vercel Hobby plan](https://vercel.com/docs/plans/hobby)

The API trusts the immediate proxy hop by default. Configure comma-separated `ForwardedHeaders__KnownNetworks` and `ForwardedHeaders__KnownProxies` in the API environment to match your deployment. The default networks cover typical private Docker networks. Caddy supplies the IP of its direct peer. For traffic routed through Vercel, that peer can be the Vercel proxy, so client IP limits may be shared. Configure each proxy in a trusted chain before increasing `ForwardedHeaders__ForwardLimit`. [ASP.NET Core proxy configuration](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/proxy-load-balancer?view=aspnetcore-10.0)
