# dotLLM local NuGet feed

## ⚠️ Licensing — resolve before merging to master / publishing the Docker image

Upstream [kkokosa/dotLLM](https://github.com/kkokosa/dotLLM) is **GPL-3.0-only**, while this repository is MIT and ships a public Docker image. `DotLLM.Server` is currently linked in-process (PackageReference in PortfolioViewer.ApiService, endpoints mapped directly), so the distributed image contains a combined work: distributing it under GPL terms would require licensing the whole combination as GPL-3.0 with corresponding source — incompatible with the project's MIT license.

Pick one of these before the branch lands on master (merging publishes the image):

1. **Process separation** — drop the `DotLLM.Server` reference, run dotLLM as a separate container/process and reach it over its OpenAI-compatible HTTP API (separate programs communicating over a network are mere aggregation; MIT stays clean). Note: users would have to build dotLLM from source anyway until #449 is released.
2. **Relicense the project** to GPL-3.0 and keep the single image.
3. **Ship client only** — strip the in-process server, document bring-your-own-server for self-hosters.
4. **Ask upstream** about dual/commercial licensing terms.

Also pin the nupkg SHA-256 hashes below when rebuilding, so committed binaries can be verified against source.

## Why these packages are built from source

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
