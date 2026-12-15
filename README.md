# XBALL — Amateur Football Club Management Platform

Proprietary web application built with **ASP.NET Core 8.0 LTS**, **Entity Framework Core**, and **PostgreSQL**.

> **Copyright Notice:** All source code, architecture, algorithms, and assets in this repository are proprietary intellectual property of XBALL. Unauthorized copying, redistribution, or commercial use is strictly prohibited.

## Local Development

### Prerequisites
- .NET 8.0 SDK

### Commands
```powershell
dotnet restore XBALL.sln
dotnet build XBALL.sln
dotnet test XBALL.sln
dotnet run --project XBALL.Web
```

## Security & Production Environment Variables
Configure the following secrets via your hosting platform (Vercel / Container Environment Variables) — never commit secrets to Git:

- `POSTGRES_URL` — PostgreSQL connection string (`sslmode=require`)
- `ASPNETCORE_ENVIRONMENT=Production`
- `ALLOWED_HOSTS` — Semicolon-separated allowed production hostnames (e.g. `xball.vn;www.xball.vn`)
- `DATA_PROTECTION_CERT_BASE64` & `DATA_PROTECTION_CERT_PASSWORD` — X.509 certificate for encrypting ASP.NET Core DataProtection keys at rest
- `ALOBALL_LEGAL_*` — Configurable Legal Entity & DPO disclosure metadata
- `Xball__Email__*` / `RESEND_API_KEY` — Optional transactional email delivery for Email Confirmation & Password Reset
- `Xball__PhoneOtp__*` / `PHONE_OTP_WEBHOOK_URL` — Optional Vietnam SMS/ZNS OTP gateway
