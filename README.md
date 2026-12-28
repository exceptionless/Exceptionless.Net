# Exceptionless .NET Clients

[![Build Windows](https://github.com/Exceptionless/Exceptionless.Net/actions/workflows/build-windows.yml/badge.svg?branch=main)](https://github.com/Exceptionless/Exceptionless.Net/actions/workflows/build-windows.yml)
[![Build OSX](https://github.com/Exceptionless/Exceptionless.Net/actions/workflows/build-osx.yml/badge.svg?branch=main)](https://github.com/Exceptionless/Exceptionless.Net/actions/workflows/build-osx.yml)
[![Build Linux](https://github.com/Exceptionless/Exceptionless.Net/actions/workflows/build-linux.yml/badge.svg?branch=main)](https://github.com/Exceptionless/Exceptionless.Net/actions/workflows/build-linux.yml)
[![NuGet Version](http://img.shields.io/nuget/v/Exceptionless.svg?style=flat)](https://www.nuget.org/packages/Exceptionless/)
[![Discord](https://img.shields.io/discord/715744504891703319)](https://discord.gg/6HxgFCx)

The definition of the word exceptionless is: to be without exception. [Exceptionless](https://exceptionless.com/) provides real-time .NET error reporting for your ASP.NET, Web API, WebForms, WPF, Console, and MVC apps. It organizes the gathered information into simple actionable data that will help your app become exceptionless!

## Using Exceptionless

Refer to the Exceptionless documentation here: [Exceptionless Docs](https://exceptionless.com/docs/).

## Trimming and Native AOT

Apps published with `PublishTrimmed` or `PublishAot` can use the `Exceptionless` package without a `TrimmerRootAssembly` entry.
Our Linux build runs [a small app](test/Exceptionless.NativeAotTest/Program.cs) that is published with `PublishAot` for Linux x64 and
.NET 10. We only checked `PublishTrimmed` by hand, with the same app. We have not tested the other Exceptionless packages, such as
`Exceptionless.MessagePack` and `Exceptionless.AspNetCore`.

These limitations remain:

- **Your own types can lose data.** The client reads their properties through reflection, and trimming removes properties that nothing
  else uses. This affects objects you attach to an event and the extra properties of custom exceptions. Attach a
  `Dictionary<string, object>` instead, or keep the properties by adding this to a method that your app calls:

  ```csharp
  [DynamicDependency(DynamicallyAccessedMemberTypes.PublicProperties, typeof(Order))]
  ```

- **Plugins and services need dependencies that the client can create.** `AddPlugin<T>()` and `Resolver.Register<TService, TImplementation>()`
  keep the constructors of the type you pass, but not those of the classes its constructor asks for. Register those classes too, or
  create the plugin yourself with `AddPlugin("key", 10, config => new MyPlugin(...))`. If the client can't create something, it logs an
  error instead of throwing. Without that plugin the event is still sent, but without a queue it is lost.
- **Stack traces have less detail with Native AOT.** They have no parameter names and, on Linux, no file names or line numbers. A type
  nested in another type can appear as part of the namespace. With `StackTraceSupport` set to `false`, frames only contain addresses.
- **The module list is empty with Native AOT**, because the app has no separate assembly files.
- **Publishing reports trim and AOT warnings for `Exceptionless`** (IL2104, IL3000, IL3002 and IL3053). Add them to `NoWarn` if your
  build treats warnings as errors.

## Getting Started (Development)

All of our [.NET clients can be installed](https://www.nuget.org/profiles/exceptionless?showAllPackages=True) via the [NuGet package manager](https://docs.nuget.org/consume/Package-Manager-Dialog).
If you need help, please contact us via in-app support or
[open an issue](https://github.com/exceptionless/Exceptionless.Net/issues/new).
We’re always here to help if you have any questions!

**This section is for development purposes only! If you are trying to use the
Exceptionless .NET libraries, please get them from NuGet.**

### Visual Studio

Using Windows and Visual Studio is preferred so all platforms can be built and
editor design surfaces are available.

1. You will need to install:
   1. [Visual Studio 2022](https://visualstudio.microsoft.com/vs/community/)
   2. [.NET 10 SDK with Visual Studio tooling](https://dotnet.microsoft.com/download)
   3. [.NET Framework 4.7.2 Developer Pack](https://dotnet.microsoft.com/download/dotnet-framework/net472)
2. Open the `Exceptionless.Net.slnx` Visual Studio solution file.
3. Select `Exceptionless.SampleConsole` as the startup project.
4. Run the project by pressing `F5` to start the console.

### Visual Studio Code

You can also use [Visual Studio Code](https://code.visualstudio.com) and build
on macOS or Linux. You lose some of the rich design surfaces and the ability to
build windows specific packages.

1. You will need to install:
   1. [Visual Studio Code](https://code.visualstudio.com)
   2. [.NET 10 SDK](https://dotnet.microsoft.com/download)
2. Open the cloned Exceptionless.Net folder.
3. Run the `Exceptionless.SampleConsole` project by pressing `F5` to start the console.

## Thanks

Thanks to all the people who have contributed!

[![contributors](https://contributors-img.web.app/image?repo=exceptionless/exceptionless.net)](https://github.com/exceptionless/exceptionless.net/graphs/contributors)
