# 07: Mix mod passes with Multiview

**What to build:** Keep compatible mod content in Multiview while preserving the order and effects of mods that expect a single active eye.

**Blocked by:** 03

**Status:** ready-for-agent

- [ ] A compatible mod pass draws both views with eye-indexed inputs and correct stereo placement.
- [ ] An isolated single-eye pass runs once per eye in the correct order while adjacent eligible terrain draws remain shared.
- [ ] When ordering or side effects make isolation unsafe, choose full stereo replay before drawing. Neither strategy drops content, repeats shared side effects or advances the world twice.
- [ ] Diagnostics distinguish isolated and full replay and identify the cause in each scenario.
