<script lang="ts">
  import { T } from "../../../lib/lang.svelte.ts";
  import type { RepoLink } from "../model/queue.ts";

  /** The link to the repository of a project, as the avatar of its owner; the first letter of the owner when there is no picture. */
  let { repo }: { repo: RepoLink } = $props();
  let broken = $state("");
  const label = $derived(T(`Открыть репозиторий: ${repo.owner}/${repo.name}`, `Open the repository: ${repo.owner}/${repo.name}`));
</script>

<a href={repo.url} target="_blank" rel="noopener" title={label} aria-label={label}>
  {#if repo.avatar && repo.avatar !== broken}
    <img src={repo.avatar} alt="" width="18" height="18" onerror={() => (broken = repo.avatar)} />
  {:else}
    <span aria-hidden="true">{repo.owner.charAt(0).toUpperCase()}</span>
  {/if}
</a>

<style>
  a { display: block; width: 18px; height: 18px; border-radius: 50%; text-decoration: none; }
  a:hover { box-shadow: 0 0 0 2px var(--link); }
  a:focus-visible { outline: none; box-shadow: var(--ring); }
  img, span { display: block; width: 100%; height: 100%; border-radius: 50%; }
  span { background: var(--track); color: var(--ink); font-size: 10.5px; font-weight: 600; line-height: 18px; text-align: center; }
</style>
