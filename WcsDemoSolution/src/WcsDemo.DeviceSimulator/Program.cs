// 独立设备模拟器进程入口：加载配置、注册仿真与 TCP 服务并运行后台宿主循环。
using Microsoft.Extensions.Hosting;
using WcsDemo.DeviceSimulator;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddDeviceSimulator(builder.Configuration);

var host = builder.Build();
await host.RunAsync();
