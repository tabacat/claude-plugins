// The entry module of the panel page. The modules only declare; their former top-level statements run here,
// in the order they had in the single script of ui.html.
import { initCore } from "./core.js";
import { initDialogs } from "./dialogs.js";
import { initActions } from "./actions.js";
import { initUsage } from "./usage.js";
import { initColumns } from "./columns.js";
import { initGroups } from "./groups.js";
import { initCi } from "./ci.js";
import { initBricks } from "./bricks.js";
import { initRender } from "./render.js";
import { initVersion } from "./version.js";
import { initSettings } from "./settings.js";
import { initProjSettings } from "./psettings.js";
import { initServer } from "./server.js";
import { initTabs } from "./tabs.js";
import { initStats } from "./stats.js";
import { initConsole } from "./console.js";
import { initConsolePanel } from "./console-panel.js";
import { initBoot } from "./boot.js";

initCore();
initDialogs();
initActions();
initUsage();
initColumns();
initGroups();
initCi();
initBricks();
initRender();
initVersion();
initSettings();
initProjSettings();
initServer();
initTabs();
initStats();
initConsole();
initConsolePanel();
initBoot();
