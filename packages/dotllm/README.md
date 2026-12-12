# dotLLM local NuGet feed

These packages are built from source because the fix for Qwen3 chat templates (Jinja slice-with-step support, kkokosa/dotLLM#449) is not released to nuget.org yet — the latest release there is 0.1.0-preview.3, which crashes with `JinjaException: Expected expression, got Colon` on any model whose template uses a stepped slice such as Qwen3's `messages[::-1]`.

- Source: https://github.com/kkokosa/dotLLM @ commit `90ef5ad`
- Packed version: `0.1.0-preview.4-g90ef5ad` (MinVer skipped, explicit `-p:Version` override)

## Rebuild after upstream moves forward

```powershell
git clone --depth 1 https://github.com/kkokosa/dotLLM dotllm-src   # or update to the desired commit
Set-Location dotllm-src
Get-ChildItem src -Directory | Where-Object Name -ne 'DotLLM.Cli' | ForEach-Object {
    dotnet pack "$($_.FullName)/$($_.Name).csproj" -c Release -o out "-p:MinVerSkip=true" "-p:Version=0.1.0-preview.4-g<sha>"
}
Copy-Item out\*.nupkg ..\..\packages\dotllm\   # then update the version in Directory.Packages.props and the NuGet.config comment
```

Once kkokosa/dotLLM releases a package containing #449, delete this folder, remove the `dotllm-local` source from `NuGet.config`, drop the two dotLLM COPY lines from the Dockerfile, and bump `DotLLM.Server` to the released version.
