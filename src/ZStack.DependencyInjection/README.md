# ZStack.DependencyInjection

仅在需要自动注册的宿主引用此包。用 `[Injection(ServiceLifetime.Scoped, typeof(IOrderService))]` 标注具体类，调用 `services.AddZStackServices(typeof(OrderService).Assembly)`。用 `ServiceDiscovery.Discover` 预览。仅检查传入程序集，不枚举目录或递归引用。反射发现要求保留类型与构造器，裁剪应用请显式注册。

每个类声明一个契约。多接口、开放泛型、键控服务和工厂使用原生 DI。相同注册幂等，冲突拒绝整批。后台服务注入 IServiceScopeFactory，每次工作调用 UseZStackScope 或 await UseZStackScopeAsync，避免将作用域服务带出回调。异步任务务必使用异步入口。
