using WcsDemoWebApi.Common;
using Xunit;

namespace WcsDemoWebApi.Tests;

/// <summary>校验 Docker Compose、Dockerfile、Nginx 反代与环境变量模板的契约一致性，防止部署配置漂移。</summary>
public sealed class DockerDeploymentConfigTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "docker-compose.yml")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("未能从测试目录向上定位仓库根目录（缺少 docker-compose.yml）");
    }

    [Fact]
    public void DockerArtifacts_AllRequiredFilesExist()
    {
        var root = FindRepoRoot();
        var requiredFiles = new[]
        {
            "docker-compose.yml",
            ".env.example",
            "WcsDemoSolution/.dockerignore",
            "WcsDemoSolution/docker/api.Dockerfile",
            "WcsDemoSolution/docker/simulator.Dockerfile",
            "WcsDemoSolution/docker/web.Dockerfile",
            "WcsDemoSolution/docker/nginx.conf",
            "WcsDemoSolution/docker/mysql/init.sql",
        };

        foreach (var relativePath in requiredFiles)
        {
            var fullPath = Path.Combine(root, relativePath);
            Assert.True(File.Exists(fullPath), $"缺少部署文件：{relativePath}");
        }
    }

    [Fact]
    public void NginxConfig_SupportsSpaApiAndSignalRWebSocketUpgrade()
    {
        var nginx = File.ReadAllText(Path.Combine(FindRepoRoot(), "WcsDemoSolution/docker/nginx.conf"));

        Assert.Contains("location /api/", nginx);
        Assert.Contains("location /hubs/", nginx);
        Assert.Contains("proxy_pass http://api:8080;", nginx);
        Assert.Contains("proxy_http_version 1.1;", nginx);
        Assert.Contains("proxy_set_header Upgrade $http_upgrade;", nginx);
        Assert.Contains("proxy_set_header Connection $connection_upgrade;", nginx);
        Assert.Contains("proxy_buffering off;", nginx);
        Assert.Contains("location = /health", nginx);
        Assert.Contains("proxy_pass http://api:8080/health;", nginx);
        Assert.Contains("try_files $uri $uri/ /index.html;", nginx);
    }

    [Fact]
    public void DockerCompose_AlignsServiceNamesEnvKeysAndNonDefaultProductionKey()
    {
        var compose = File.ReadAllText(Path.Combine(FindRepoRoot(), "docker-compose.yml"));

        Assert.Contains("image: mysql:8.0.36", compose);
        Assert.Contains("""MYSQL_PWD=\"$$MYSQL_ROOT_PASSWORD\" mysqladmin ping""", compose);
        Assert.Contains("Database__AutoMigrate: \"true\"", compose);
        Assert.Contains("ConnectionStrings__WcsDatabase:", compose);
        Assert.Contains("Jwt__SigningKey:", compose);
        Assert.Contains("SimulatorAuth__ApiKey:", compose);
        Assert.Contains("Wcs__SimulatorHost: \"simulator\"", compose);
        Assert.Contains("Simulator__ListenAddress: \"0.0.0.0\"", compose);
        Assert.Contains("Simulator__Layout__Type: \"Api\"", compose);
        Assert.Contains("Simulator__Layout__EndpointUrl: \"http://api:8080/api/v1/layouts/simulator\"", compose);
        Assert.Contains("Simulator__Layout__ApiKey:", compose);
        Assert.Contains("Simulator__StatePersistence__Enabled: \"true\"", compose);
        Assert.Contains("Simulator__StatePersistence__FilePath: \"/app/state/simulator-state.json\"", compose);
        Assert.Contains("simulator_state:/app/state", compose);
        Assert.Contains("simulator_state:", compose);
        Assert.Contains("${WEB_PORT:-8080}:80", compose);
        Assert.DoesNotContain(RuntimeSecurityValidator.DefaultPlaceholderSigningKey, compose);
    }

    [Fact]
    public void SimulatorDockerfile_PreparesWritableStateDirectoryForNonRootUser()
    {
        var dockerfile = File.ReadAllText(Path.Combine(FindRepoRoot(), "WcsDemoSolution/docker/simulator.Dockerfile"));

        Assert.Contains("mkdir -p /app/state && chown -R ${APP_UID}:${APP_UID} /app/state", dockerfile);
        Assert.Contains("ENV Simulator__StatePersistence__Enabled=true", dockerfile);
        Assert.Contains("ENV Simulator__StatePersistence__FilePath=/app/state/simulator-state.json", dockerfile);
    }

    [Fact]
    public void MysqlInitEnvTemplateAndGitIgnore_FollowSafeDeploymentDefaults()
    {
        var root = FindRepoRoot();

        var initSql = File.ReadAllText(Path.Combine(root, "WcsDemoSolution/docker/mysql/init.sql"));
        Assert.Contains("ALTER DATABASE CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;", initSql);
        Assert.DoesNotContain("`wcsdemo`", initSql);

        var compose = File.ReadAllText(Path.Combine(root, "docker-compose.yml"));
        var envKeys = File.ReadAllLines(Path.Combine(root, ".env.example"))
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith('#') && line.Contains('='))
            .Select(line => line[..line.IndexOf('=')].Trim())
            .ToArray();

        Assert.NotEmpty(envKeys);
        foreach (var key in envKeys)
        {
            Assert.True(
                compose.Contains($"${{{key}:-", StringComparison.Ordinal)
                || compose.Contains($"${{{key}}}", StringComparison.Ordinal),
                $".env.example 中的环境变量 {key} 未在 docker-compose.yml 中引用");
        }

        var gitIgnoreLines = File.ReadAllLines(Path.Combine(root, ".gitignore"))
            .Select(line => line.Trim())
            .ToArray();
        Assert.Contains(".env", gitIgnoreLines);
        Assert.Contains("!.env.example", gitIgnoreLines);
    }
}
