# Contributing to Shirabe

Thank you for your interest in contributing to Shirabe. Contributions in the form of bug reports, feature requests,
code, documentation and translations are welcome.

## Reporting issues

Before opening an issue:

- Search existing issues to avoid duplicates.
- Ensure that you are using the latest available version.
- Select the appropriate issue template.
- Provide sufficient information to reproduce or understand the issue.

For security vulnerabilities, please follow our [Security Policy](SECURITY.md).

## Development setup

Shirabe is written in C# using .NET and Avalonia UI.

Clone the repository:

```sh
git clone https://github.com/zimavi/Shirabe.Client.git
cd Shirabe.Client
```

Install the .NET SDK specified in `global.json`, along with any workloads required for your target platform.

Open `Shirabe.Client.slnx` in your preferred development environment.

Restore project dependencies:

```sh
dotnet restore
```

Build the relevant project for your target platform (for now, only `Shirabe.Client.Desktop` works).

## Coding conventions

- Follow the conventions defined in `.editorconfig`.
- Maintain consistency with the surrounding code.
- Prefer clear, maintainable implementations over unnecessary abstractions.
- Avoid unrelated changes within a single pull request.
- Use meaningful names for types, members and variables.
- Add or update tests where appropriate.
- Avoid hardcoding user-facing strings.

Before submitting a pull request, verify source formatting:

```sh
dotnet format --verify-no-changes
```

To apply formatting automatically:

```sh
dotnet format
```

## Branch naming

Use descriptive branch names that reflect the purpose of the change.

Examples:

- `feat/mpris-support`
- `fix/playback-state`
- `refactor/audio-engine`
- `docs/installation`
- `ci/format-validation`

## Commit messages

Shirabe follows the [Conventional Commits](https://www.conventionalcommits.org/) specification.

Examples:

```text
feat(playback): add queue persistence
fix(audio): prevent playback interruptions
perf(library): improve track indexing
refactor(lyrics): simplify synchronization logic
docs: update installation instructions
ci: add formatting validation
chore(deps): update dependencies
```

Pull request titles must also follow this convention, as they may become the commit message when squash merged.

## Pull requests

When submitting a pull request:

1. Keep the changes focused on a single feature, fix or task.
2. Reference related issues where applicable.
3. Describe the implementation and motivation.
4. Explain how the changes were tested.
5. Include screenshots or recordings for visual changes.
6. Complete the pull request checklist.
7. Ensure that the required CI checks pass.

The `Maintainer review` status waits until the maintainer, or the [code owners](CODEOWNERS) of everything you changed,
approve. An approval stays when you push again. A change request from anyone with write access blocks until that reviewer
approves or the review is dismissed. Details: [review policy](REVIEW_POLICY.md).

Use draft pull requests for work that is not yet ready for review.

For substantial architectural changes, consider opening an issue before beginning implementation.

## Localisation

Shirabe uses `.resx` resource files for localisation and Crowdin for translation management.

When introducing user-facing text:

- Add the source string to the appropriate resource file.
- Use the localisation service rather than hardcoded strings.
- Preserve formatting placeholders and their intended meaning.
- Provide sufficient context for translators where necessary.

Translations should normally be contributed through Crowdin rather than by manually editing translated resource files.

## Dependency management

Follow the existing central package management configuration in `Directory.Packages.props`.

Avoid introducing new dependencies without a clear justification. Consider licensing, maintenance status, security and
cross-platform compatibility.

## Community standards

All contributors are expected to follow our [Code of Conduct](CODE_OF_CONDUCT.md).

By contributing, you agree that your contributions will be distributed under the project's
existing [licence](../LICENSE.txt).
