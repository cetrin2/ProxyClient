# ProxyClient

[![Build](https://img.shields.io/badge/build-passing-brightgreen)](https://github.com/cetrin2/ProxyClient/actions)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)](https://dotnet.microsoft.com/)
[![Platform](https://img.shields.io/badge/platform-Windows-0078D6)](https://www.microsoft.com/windows)

ProxyClient is a Windows desktop proxy client built with C# and WPF on .NET 10. The project is designed to manage proxy profiles, establish HTTP CONNECT sessions, monitor connection health, and keep non-secret configuration locally while protecting credentials with Windows secure storage.

## Features

- Manage multiple proxy profiles
- Connect and disconnect from a selected proxy
- Support HTTP CONNECT proxy tunnels
- Track connection state, runtime errors, and bridge status
- Keep settings separate from secrets
- Use Windows DPAPI / ProtectedData for secure local credential storage
- Replaceable protocol and connection abstractions
- Automated unit tests for the core library

## Screenshots

![Application UI](https://via.placeholder.com/1200x700?text=ProxyClient+UI)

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

## Roadmap

- Add profile import/export
- Improve error reporting and diagnostics
- Add richer connection history and log viewer
- Introduce additional proxy protocols when needed
- Polish UI workflow and accessibility

## Notes

The application is focused on local management of proxy settings and connection diagnostics for Windows-based environments. It keeps protocol implementations replaceable and avoids storing sensitive data in plain text.

---

# ProxyClient

[![Build](https://img.shields.io/badge/build-passing-brightgreen)](https://github.com/cetrin2/ProxyClient/actions)
[![Лицензия: MIT](https://img.shields.io/badge/%D0%9B%D0%B8%D1%86%D0%B5%D0%BD%D0%B7%D0%B8%D1%8F-MIT-blue.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)](https://dotnet.microsoft.com/)
[![Платформа](https://img.shields.io/badge/%D0%BF%D0%BB%D0%B0%D1%82%D1%84%D0%BE%D1%80%D0%BC%D0%B0-Windows-0078D6)](https://www.microsoft.com/windows)

ProxyClient — это настольный клиент прокси для Windows, созданный на C# и WPF с использованием .NET 10. Проект предназначен для управления профилями прокси, установки HTTP CONNECT-соединений, мониторинга состояния подключения и локального хранения не секретных настроек при этом защищая учетные данные с помощью безопасного хранилища Windows.

## Возможности

- Управление несколькими профилями прокси
- Подключение и отключение от выбранного прокси
- Поддержка HTTP CONNECT proxy tunnel
- Отслеживание состояния соединения, ошибок выполнения и статуса bridge
- Разделение настроек и секретов
- Использование Windows DPAPI / ProtectedData для безопасного хранения учетных данных
- Подмена протоколов и абстракций соединения
- Автоматизированные unit-тесты для ядра приложения

## Скриншоты

![Интерфейс приложения](https://via.placeholder.com/1200x700?text=ProxyClient+UI)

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

## Roadmap

- Добавить импорт/экспорт профилей
- Улучшить диагностику ошибок и журналов
- Добавить историю соединений и просмотр логов
- Подключать дополнительные протоколы при необходимости
- Улучшить интерфейс и доступность

## Примечания

Приложение ориентировано на локальное управление настройками прокси и диагностику соединения в среде Windows. Оно сохраняет протоколы заменяемыми и не хранит конфиденциальные данные в открытом виде.
