---
starter_id: dotnet
package_manager: dotnet
project_name: yet-another-media-archive
hints:
  language_family: dotnet
  team_size: solo
  deployment_target: self-host
  ci_provider: github-actions
  ci_default_flow: manual-promotion
  bootstrapper_confidence: verified
  path_taken: custom
  quality_override: false
  self_check_answers:
    typed: true
    from_official_starter: true
    conventions: true
    docs_current: true
    can_judge_agent: true
  has_auth: true
  has_payments: false
  has_realtime: false
  has_ai: false
  has_background_jobs: false
---

## Why this stack

Keep the existing .NET 10 solution (MediaArchive.sln: CLI, Core and Tests projects); do not scaffold a new project over it. The `dotnet` starter id records the language family only: its template creates an ASP.NET Core web API, which does not fit this local command-line tool. The product runs on the user's PC, so hosting is self-host, with GitHub Actions checks and manual releases. Explicit C# types, a familiar solution layout and the developer's ability to judge agent output support a solo, after-hours, 20-week build. Google sign-in is needed only for Google Photos cleanup.
