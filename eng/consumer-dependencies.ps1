# 独立规定每个消费者允许出现的 ZStack 包。不能从还原结果生成预期。
function Get-ZStackConsumerDependencies {
    $expected = @{}
    $expected['ZStack.Caching'] = @()
    $expected['ZStack.Caching.Redis'] = @('ZStack.Caching')
    $expected['CacheDemo'] = @('ZStack.Caching', 'ZStack.Caching.Redis')
    $expected['ZStack.Caching.Tests'] = @('ZStack.Caching', 'ZStack.Caching.Redis')
    $expected['Console'] = @('ZStack.Configuration')
    $expected['WebApi'] = @('ZStack.AspNetCore')
    $expected['ZStack.Extensions'] = @()
    $expected['ExtensionsDemo'] = @('ZStack.Extensions')
    $expected['ZStack.Extensions.Tests'] = @('ZStack.Extensions')
    $expected['ZStack.Serialization.Json'] = @()
    $expected['ZStack.Serialization.Json.Tests'] = @('ZStack.Serialization.Json')
    $expected['ZStack.AspNetCore.Json'] = @('ZStack.Serialization.Json')
    $json = @('ZStack.Serialization.Json', 'ZStack.AspNetCore.Json', 'ZStack.AspNetCore.OpenApi')
    $expected['JsonDemo'] = $json
    $expected['ZStack.AspNetCore.Json.Tests'] = ($json + 'ZStack.AspNetCore' + 'ZStack.AspNetCore.UnifyResult')
    $expected['ZStack.AspNetCore.OpenApi'] = @()
    $expected['ZStack.AspNetCore.Scalar'] = @('ZStack.AspNetCore.OpenApi')
    $docs = @('ZStack.AspNetCore.OpenApi', 'ZStack.AspNetCore.Scalar')
    $expected['OpenApiDemo'] = $docs
    $expected['ZStack.AspNetCore.OpenApi.Tests'] = $docs
    $expected['ZStack.Exceptions'] = @()
    $errors = @('ZStack.AspNetCore', 'ZStack.Exceptions')
    $expected['ZStack.AspNetCore.Exceptions'] = $errors
    $errors += 'ZStack.AspNetCore.Exceptions'
    $expected['ZStack.Exceptions.Tests'] = $errors
    $expected['ZStack.AspNetCore.UnifyResult'] = @('ZStack.AspNetCore')
    $expected['ZStack.AspNetCore.UnifyResult.Tests'] = @(
        'ZStack.AspNetCore', 'ZStack.AspNetCore.UnifyResult', 'ZStack.AspNetCore.OpenApi')
    $expected['ApiResultsDemo'] = ($errors + $docs + 'ZStack.AspNetCore.UnifyResult')
    $expected['ZStack.Configuration'] = @()
    $expected['ZStack.Configuration.Tests'] = @('ZStack.Configuration')
    $expected['ZStack.Configuration.Yaml'] = @('ZStack.Configuration')
    $directory = @('ZStack.Configuration', 'ZStack.Configuration.Yaml')
    $expected['ZStack.Configuration.Yaml.Tests'] = $directory
    foreach ($library in 'ZStack.Options', 'ZStack.IO', 'ZStack.Diagnostics') {
        $expected[$library] = @()
        $expected["$library.Tests"] = @($library)
    }
    $expected['ReportDemo'] = ($directory + 'ZStack.Options' + 'ZStack.IO' + 'ZStack.Diagnostics')
    $expected['ZStack.AspNetCore'] = @()
    $expected['ZStack.AspNetCore.Tests'] = @('ZStack.Configuration', 'ZStack.AspNetCore')
    $expected['ZStack.Logging.Serilog'] = @()
    $expected['ZStack.Logging.Serilog.Tests'] = @('ZStack.Logging.Serilog')
    $expected['SerilogDemo'] = @('ZStack.Logging.Serilog')
    $expected['ZStack.OpenTelemetry'] = @()
    $expected['ZStack.OpenTelemetry.AspNetCore'] = @('ZStack.OpenTelemetry')
    $expected['OpenTelemetryDemo'] = @('ZStack.OpenTelemetry')
    $expected['ZStack.OpenTelemetry.Tests'] = @(
        'ZStack.Diagnostics', 'ZStack.QingTui', 'ZStack.QingTui.AspNetCore',
        'ZStack.OpenTelemetry', 'ZStack.OpenTelemetry.AspNetCore', 'ZStack.SqlSugar', 'ZStack.Caching',
        'ZStack.Messaging.EasyNetQ', 'ZStack.Hangfire')
    $expected['ZStack.SqlSugar'] = @()
    $expected['ZStack.SqlSugar.Caching'] = @('ZStack.SqlSugar', 'ZStack.Caching')
    $queries = @('ZStack.SqlSugar', 'ZStack.Caching', 'ZStack.SqlSugar.Caching', 'ZStack.Caching.Redis')
    $expected['ZStack.SqlSugar.Caching.Tests'] = $queries
    $expected['SqlSugarCacheDemo'] = ($queries + 'ZStack.Serialization.Json')
    $expected['ZStack.Hangfire'] = @()
    $expected['ZStack.Hangfire.SqlServer'] = @('ZStack.Hangfire')
    $expected['ZStack.Hangfire.Console'] = @('ZStack.Hangfire')
    $expected['ZStack.Hangfire.AspNetCore'] = @('ZStack.Hangfire')
    $expected['ZStack.Hangfire.Tests'] = @('ZStack.Hangfire', 'ZStack.Hangfire.Console')
    $expected['ZStack.Hangfire.Redis'] = @('ZStack.Hangfire')
    $expected['ZStack.Hangfire.PostgreSql'] = @('ZStack.Hangfire')
    $expected['ZStack.Hangfire.Serilog'] = @('ZStack.Hangfire', 'ZStack.Hangfire.Console')
    $expected['ZStack.Hangfire.IntegrationTests'] = @(
        'ZStack.Hangfire', 'ZStack.Hangfire.SqlServer', 'ZStack.Hangfire.Console',
        'ZStack.Hangfire.Redis', 'ZStack.Hangfire.PostgreSql', 'ZStack.Hangfire.Serilog', 'ZStack.Logging.Serilog')
    $expected['ZStack.Hangfire.AspNetCore.Tests'] = @('ZStack.Hangfire', 'ZStack.Hangfire.Console', 'ZStack.Hangfire.AspNetCore')
    $expected['HangfireDemo'] = @('ZStack.Hangfire', 'ZStack.Hangfire.SqlServer', 'ZStack.Hangfire.Console')
    $expected['ZStack.Messaging.EasyNetQ'] = @()
    $qt = @('ZStack.Caching', 'ZStack.QingTui')
    $expected['ZStack.QingTui'] = @('ZStack.Caching')
    $expected['ZStack.QingTui.Redis'] = ($qt + 'ZStack.Caching.Redis')
    $expected['ZStack.QingTui.AspNetCore'] = $qt
    $expected['ZStack.QingTui.Tests'] = $qt
    $expected['ZStack.QingTui.Redis.Tests'] = ($qt + 'ZStack.Caching.Redis' + 'ZStack.QingTui.Redis')
    $expected['ZStack.QingTui.AspNetCore.Tests'] = ($qt + 'ZStack.QingTui.AspNetCore')
    $expected['QingTuiDemo'] = $qt
    $expected['EventBusDemo'] = @('ZStack.Messaging.EasyNetQ')
    $expected['ZStack.Messaging.EasyNetQ.Tests'] = @('ZStack.Messaging.EasyNetQ')
    $expected['SqlSugarDemo'] = @('ZStack.SqlSugar')
    $expected['ZStack.SqlSugar.Tests'] = @('ZStack.SqlSugar')
    $expected['ZStack.DependencyInjection'] = @()
    $expected['ZStack.DependencyInjection.Tests'] = @('ZStack.DependencyInjection')
    $expected['ZStack.Ids'] = @()
    $expected['ZStack.Ids.Redis'] = @('ZStack.Ids')
    $expected['ZStack.Ids.Tests'] = @('ZStack.Ids', 'ZStack.Ids.Redis')
    $expected['ZStack.SqlSugar.IntegrationTests'] = @('ZStack.SqlSugar', 'ZStack.Ids', 'ZStack.Ids.Redis')
    $expected['DeploymentModels'] = @()
    $expected['ZStack.Database.Deploy'] = @()
    $expected['ZStack.Database.Deploy.Tests'] = @('ZStack.SqlSugar')
    $expected['ZStack.TemplateTests'] = @()
    return $expected
}
