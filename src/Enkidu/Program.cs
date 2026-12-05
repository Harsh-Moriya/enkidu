using Enkidu;
using Enkidu.Cli;
using Enkidu.Service;

return await CliApp.RunAsync(args, LocalInstallation.Resolve(Environment.GetEnvironmentVariable), ServeCommand.RunAsync);
