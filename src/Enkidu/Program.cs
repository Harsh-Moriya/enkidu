using Enkidu;
using Enkidu.Cli;
using Enkidu.Service;

return args is ["serve"]
    ? await ServeCommand.RunAsync()
    : await CliApp.RunAsync(args, LocalInstallation.Resolve(Environment.GetEnvironmentVariable));
