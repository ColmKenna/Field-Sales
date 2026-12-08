#!/usr/bin/env node
/**
 * query-plan.js — Token-efficient CLI & module for querying plan-data.js
 *
 * Usage:
 *   node query-plan.js <command> [args] [options]
 *
 * Run `node query-plan.js help` for all commands.
 */

'use strict';

const fs = require('fs');
const path = require('path');
const vm = require('vm');

// ---------------------------------------------------------------------------
// Loader
// ---------------------------------------------------------------------------

function loadPlan(filePath = path.join(__dirname, 'plan-data.js')) {
  const code = fs.readFileSync(filePath, 'utf8');
  const sandbox = { window: {} };
  vm.runInNewContext(code, sandbox, { filename: filePath });
  if (!sandbox.window.DELIVERY_PLAN) {
    throw new Error(`No window.DELIVERY_PLAN found in ${filePath}`);
  }
  return sandbox.window.DELIVERY_PLAN;
}

// ---------------------------------------------------------------------------
// Helpers
// ---------------------------------------------------------------------------

function getStatus(plan, wiId) {
  return (plan.workItemStatus && plan.workItemStatus[wiId]) || 'todo';
}

function getExtra(story, label) {
  const entry = (story.extra || []).find(
    (e) => e.label.toLowerCase() === label.toLowerCase()
  );
  return entry ? entry.value : null;
}

function compactWi(plan, wi) {
  return {
    id: wi.id,
    title: wi.title,
    phaseId: wi.phaseId,
    status: getStatus(plan, wi.id),
    tier: wi.tier,
    complexity: wi.complexity,
    risk: wi.risk ? wi.risk.level : null,
    dependsOn: wi.dependsOn || [],
    blocks: wi.blocks || [],
    storyRefs: wi.storyRefs || [],
  };
}

function compactStory(story) {
  return {
    id: story.id,
    sourceId: getExtra(story, 'Source story ID'),
    title: story.title,
    role: story.role,
    moscow: story.moscow,
    stage: getExtra(story, 'Stage'),
    boundedContext: getExtra(story, 'Bounded context'),
    implementedBy: story.implementedBy || [],
  };
}

function parseArgs(argv) {
  const positional = [];
  const flags = {};
  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i];
    if (arg.startsWith('--')) {
      const key = arg.slice(2);
      const next = argv[i + 1];
      if (!next || next.startsWith('--')) {
        flags[key] = true;
      } else {
        flags[key] = next;
        i++;
      }
    } else {
      positional.push(arg);
    }
  }
  return { positional, flags };
}

// ---------------------------------------------------------------------------
// Query API
// ---------------------------------------------------------------------------

function createQueryApi(plan) {
  const wiById = new Map((plan.workItems || []).map((w) => [w.id.toUpperCase(), w]));
  const storyById = new Map((plan.stories || []).map((s) => [s.id.toUpperCase(), s]));

  return {
    summary() {
      const statusCounts = {};
      for (const wi of plan.workItems || []) {
        const st = getStatus(plan, wi.id);
        statusCounts[st] = (statusCounts[st] || 0) + 1;
      }
      return {
        consoleId: plan.consoleId,
        title: plan.title,
        generatedUtc: plan.generatedUtc,
        totalPhases: (plan.phases || []).length,
        totalStories: (plan.stories || []).length,
        totalWorkItems: (plan.workItems || []).length,
        statusCounts,
        readyToStart: this.ready().map((w) => `${w.id}: ${w.title}`),
      };
    },

    phases() {
      return (plan.phases || []).map((p) => {
        const items = (plan.workItems || []).filter((w) => w.phaseId === p.id);
        const done = items.filter((w) => getStatus(plan, w.id) === 'done').length;
        return {
          id: p.id,
          shortName: p.shortName,
          name: p.name,
          delivers: p.delivers,
          progress: `${done}/${items.length}`,
        };
      });
    },

    ready() {
      return (plan.workItems || [])
        .filter((wi) => {
          const st = getStatus(plan, wi.id);
          if (st === 'done' || st === 'blocked' || wi.deferred) return false;
          return (wi.dependsOn || []).every((depId) => getStatus(plan, depId) === 'done');
        })
        .map((wi) => compactWi(plan, wi));
    },

    wis(filters = {}) {
      let items = plan.workItems || [];
      if (filters.phase) {
        const p = filters.phase.toLowerCase();
        items = items.filter((w) => w.phaseId.toLowerCase() === p);
      }
      if (filters.status) {
        const s = filters.status.toLowerCase();
        items = items.filter((w) => getStatus(plan, w.id).toLowerCase() === s);
      }
      if (filters.tier) {
        const t = filters.tier.toLowerCase();
        items = items.filter((w) => (w.tier || '').toLowerCase() === t);
      }
      if (filters.complexity) {
        const c = filters.complexity.toLowerCase();
        items = items.filter((w) => (w.complexity || '').toLowerCase() === c);
      }
      if (filters.risk) {
        const r = filters.risk.toLowerCase();
        items = items.filter((w) => ((w.risk && w.risk.level) || '').toLowerCase() === r);
      }
      if (filters.story) {
        const st = filters.story.toUpperCase();
        items = items.filter((w) => (w.storyRefs || []).map((x) => x.toUpperCase()).includes(st));
      }
      return items.map((wi) => compactWi(plan, wi));
    },

    wi(id, { full = false } = {}) {
      const item = wiById.get(id.toUpperCase());
      if (!item) return { error: `Work item not found: ${id}` };
      const result = { status: getStatus(plan, item.id), ...item };
      if (!full && result.prompts) {
        // Omit prompts.full by default to save tokens
        result.prompts = {
          short: result.prompts.short,
          full: '[omitted — run `prompt ' + item.id + ' full` or pass --full]',
        };
      }
      return result;
    },

    prompt(id, variant = 'short') {
      const item = wiById.get(id.toUpperCase());
      if (!item) return `Error: Work item not found: ${id}`;
      if (!item.prompts || !item.prompts[variant]) {
        return `Error: Prompt variant "${variant}" not found for ${id}`;
      }
      return item.prompts[variant];
    },

    deps(id) {
      const item = wiById.get(id.toUpperCase());
      if (!item) return { error: `Work item not found: ${id}` };
      const mapRef = (refId) => {
        const ref = wiById.get(refId.toUpperCase());
        return {
          id: refId,
          title: ref ? ref.title : '(unknown)',
          status: getStatus(plan, refId),
        };
      };
      return {
        id: item.id,
        title: item.title,
        status: getStatus(plan, item.id),
        dependsOn: (item.dependsOn || []).map(mapRef),
        blocks: (item.blocks || []).map(mapRef),
      };
    },

    stories(filters = {}) {
      let items = plan.stories || [];
      if (filters.context) {
        const q = filters.context.toLowerCase();
        items = items.filter((s) => (getExtra(s, 'Bounded context') || '').toLowerCase().includes(q));
      }
      if (filters.role) {
        const q = filters.role.toLowerCase();
        items = items.filter((s) => (s.role || '').toLowerCase().includes(q));
      }
      if (filters.stage) {
        const q = filters.stage.toLowerCase();
        items = items.filter((s) => (getExtra(s, 'Stage') || '').toLowerCase() === q);
      }
      if (filters.moscow) {
        const q = filters.moscow.toLowerCase();
        items = items.filter((s) => (s.moscow || '').toLowerCase().includes(q));
      }
      if (filters.wi) {
        const q = filters.wi.toUpperCase();
        items = items.filter((s) => (s.implementedBy || []).map((x) => x.toUpperCase()).includes(q));
      }
      return items.map(compactStory);
    },

    story(id) {
      const key = id.toUpperCase();
      let found = storyById.get(key);
      if (!found) {
        // Also allow lookup by Source story ID (e.g. IA-001, US-03)
        found = (plan.stories || []).find(
          (s) => (getExtra(s, 'Source story ID') || '').toUpperCase() === key
        );
      }
      return found || { error: `Story not found: ${id}` };
    },

    search(term) {
      const q = term.toLowerCase();
      const matchedWis = (plan.workItems || [])
        .filter((w) => {
          const hay = [
            w.id,
            w.title,
            w.rationale,
            ...(w.guidance?.tasks || []),
            ...(w.guidance?.contract?.entities || []),
            ...(w.guidance?.contract?.endpoints || []),
          ]
            .join(' ')
            .toLowerCase();
          return hay.includes(q);
        })
        .map((w) => compactWi(plan, w));

      const matchedStories = (plan.stories || [])
        .filter((s) => {
          const hay = [s.id, s.title, s.iWant, s.soThat, ...(s.acceptanceCriteria || [])]
            .join(' ')
            .toLowerCase();
          return hay.includes(q);
        })
        .map(compactStory);

      return { query: term, workItems: matchedWis, stories: matchedStories };
    },

    decisions(section) {
      if (!plan.decisions) return { error: 'No decisions section in plan.' };
      if (!section) return plan.decisions;
      return plan.decisions[section] || { error: `Unknown decisions section: ${section}` };
    },

    arch(section) {
      if (!plan.architecture) return { error: 'No architecture section in plan.' };
      if (!section) return plan.architecture;
      return plan.architecture[section] || { error: `Unknown architecture section: ${section}` };
    },
  };
}

// ---------------------------------------------------------------------------
// CLI Entrypoint
// ---------------------------------------------------------------------------

const HELP = `
query-plan.js — Query plan-data.js without loading the whole file

Commands:
  summary                                Overview, status counts, and ready items
  phases                                 List phases with completion progress
  ready                                  Unblocked todo or active items with completed dependencies (excludes deferred)
  wis [--phase --status --tier --complexity --risk --story]
                                         Filter work items (compact list)
  wi <WI-ID> [--full]                    Get work item details (omits full prompt by default)
  prompt <WI-ID> [short|full]            Print raw agent prompt for a work item
  deps <WI-ID>                           Show upstream dependsOn and downstream blocks
  stories [--context --role --stage --moscow --wi]
                                         Filter user stories (compact list)
  story <US-ID|SOURCE-ID>                Get full story + acceptance criteria
  search <term>                          Search across work items and stories
  decisions [missingInformation|inferences|carriedOver]
                                         Query plan decisions
  arch [stack|solutionLayout|apiSurface|authTopology|deferredFrontEnds]
                                         Query architecture section

Global option:
  --file <path>                          Path to plan-data.js (defaults to the sibling plan-data.js)
`.trim();

if (require.main === module) {
  const { positional, flags } = parseArgs(process.argv.slice(2));
  const [cmd, ...args] = positional;

  if (!cmd || cmd === 'help' || flags.help) {
    console.log(HELP);
    process.exit(0);
  }

  try {
    const plan = loadPlan(flags.file || path.join(__dirname, 'plan-data.js'));
    const api = createQueryApi(plan);

    let out;
    switch (cmd) {
      case 'summary':
        out = api.summary();
        break;
      case 'phases':
        out = api.phases();
        break;
      case 'ready':
        out = api.ready();
        break;
      case 'wis':
        out = api.wis(flags);
        break;
      case 'wi':
        if (!args[0]) throw new Error('Usage: wi <WI-ID> [--full]');
        out = api.wi(args[0], { full: Boolean(flags.full) });
        break;
      case 'prompt':
        if (!args[0]) throw new Error('Usage: prompt <WI-ID> [short|full]');
        console.log(api.prompt(args[0], args[1] || 'short'));
        process.exit(0);
      case 'deps':
        if (!args[0]) throw new Error('Usage: deps <WI-ID>');
        out = api.deps(args[0]);
        break;
      case 'stories':
        out = api.stories(flags);
        break;
      case 'story':
        if (!args[0]) throw new Error('Usage: story <US-ID|SOURCE-ID>');
        out = api.story(args[0]);
        break;
      case 'search':
        if (!args[0]) throw new Error('Usage: search <term>');
        out = api.search(args.join(' '));
        break;
      case 'decisions':
        out = api.decisions(args[0]);
        break;
      case 'arch':
        out = api.arch(args[0]);
        break;
      default:
        console.error(`Unknown command: ${cmd}\n`);
        console.log(HELP);
        process.exit(1);
    }

    console.log(JSON.stringify(out, null, 2));
  } catch (err) {
    console.error(`Error: ${err.message}`);
    process.exit(1);
  }
}

module.exports = { loadPlan, createQueryApi };