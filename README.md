# ProxyClient

ProxyClient is a Windows desktop proxy client built with C# and WPF on .NET 10. The project is designed to manage proxy profiles, connect to HTTP CONNECT proxies, monitor connection state, and store non-secret configuration locally while keeping credentials protected in the Windows secure storage.

## Features

- Manage multiple proxy profiles
- Connect and disconnect from a selected proxy
- Support HTTP CONNECT proxy tunnels
- Track connection state and runtime errors
- Keep settings separate from secrets
- Use Windows DPAPI / ProtectedData for secure local credential storage
- Replaceable protocol and connection abstractions
- Automated unit tests for the core library

## Project structure

- `ProxyClient.App` — WPF UI and presentation logic
- `ProxyClient.Core` — networking, proxy logic, settings, validation, and services
- `ProxyClient.Tests` — unit tests for the core layer

## Requirements

- Windows
- .NET 10 SDK
- WPF support enabled

## Run

```bash
dotnet run --project ProxyClient.App/ProxyClient.App.csproj
```

## Build and tests

```bash
dotnet build

dotnet test
```

## Notes

The application is focused on local management of proxy settings and connection diagnostics for Windows-based environments. It keeps protocol implementations replaceable and avoids storing sensitive data in plain text.

---

# ProxyClient

ProxyClient — это настольный клиент прокси для Windows, созданный на C# и WPF с использованием .NET 10. Проект предназначен для управления профилями прокси, подключения к HTTP CONNECT прокси, отслеживания состояния соединения и сохранения не секретных настроек локально, при этом защищая учетные данные в безопасном хранилище Windows.

## Возможности

- Управление несколькими профилями прокси
- Подключение и отключение от выбранного прокси
- Поддержка HTTP CONNECT proxy tunnel
- Отслеживание состояния соединения и ошибок выполнения
- Разделение настроек и секретов
- Использование Windows DPAPI / ProtectedData для безопасного хранения учетных данных
- Подмена протоколов и абстракций соединения
- Автоматизированные unit-тесты для ядра приложения

## Структура проекта

- `ProxyClient.App` — WPF UI и логика представления
- `ProxyClient.Core` — сетевой код, логика прокси, настройки, валидация и сервисы
- `ProxyClient.Tests` — unit-тесты для core-слоя

## Требования

- Windows
- .NET 10 SDK
- Поддержка WPF

## Запуск

```bash
dotnet run --project ProxyClient.App/ProxyClient.App.csproj
```

## Сборка и тесты

```bash
dotnet build

dotnet test
```

## Примечания

Приложение ориентировано на локальное управление настройками прокси и диагностику соединения в среде Windows. Оно сохраняет протоколы заменяемыми и не хранит конфиденциальные данные в открытом виде.
