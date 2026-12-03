const repository = "https://github.com/jiripolasek/TimersExtension";

export const site = {
  name: "Timers for Command Palette",
  description: "An extension for PowerToys Command Palette. Run countdowns, record laps, and see live times on the Dock.",
  repository,
  issues: `${repository}/issues`,
  releases: `${repository}/releases`,
  cliGuide: `${repository}/blob/master/docs/cli.md`,
  author: "https://jiripolasek.com",
  powerToys: "https://apps.microsoft.com/detail/XP89DCGQ3K6VLD",
  dockGuide: "https://learn.microsoft.com/en-us/windows/powertoys/command-palette/dock",
  store: "https://apps.microsoft.com/detail/9P32P0T1C3VX",
  winget: "winget install --exact --id 9P32P0T1C3VX --source msstore",
};

export function withBase(path = "") {
  return `${import.meta.env.BASE_URL.replace(/\/?$/, "/")}${path.replace(/^\/+/, "")}`;
}
