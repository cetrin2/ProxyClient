# AGENTS.md

## Project

Windows proxy client written in C# using .NET 10 and WPF.

## Structure

- `ProxyClient.App` contains only WPF UI and presentation logic.
- `ProxyClient.Core` contains proxy connections, configuration, validation,
  networking abstractions, and application services.
- `ProxyClient.Tests` contains unit tests for `ProxyClient.Core`.

## Commands

- Restore: `dotnet restore`
- Build: `dotnet build`
- Test: `dotnet test`
- Run: `dotnet run --project ProxyClient.App`

## Engineering rules

- Use nullable reference types.
- Use async APIs for network and file operations.
- Pass `CancellationToken` through cancellable async operations.
- Do not block async code with `.Result` or `.Wait()`.
- Keep networking code out of WPF code-behind.
- Prefer dependency injection and small interfaces.
- Do not add NuGet packages without explaining why they are necessary.
- Do not add MySQL or another database unless explicitly requested.
- Never store proxy passwords or tokens in plain text.
- Use Windows Credential Manager or Windows DPAPI for local secrets.
- Do not disable TLS certificate validation.
- Do not implement custom cryptography.
- Add or update tests when changing `ProxyClient.Core`.
- After changes, run `dotnet build` and `dotnet test`.

## Initial scope

- Manage proxy profiles.
- Connect and disconnect.
- Display connection state and errors.
- Support cancellation and timeouts.
- Store non-secret settings locally.
- Keep protocol implementations replaceable.