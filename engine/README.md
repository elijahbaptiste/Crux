<div align="center">

<img src="../app/icon.svg" alt="" width="96">

<h1>CruxVK</h1>

<p><strong>A modern model on a 2017 graphics card.</strong></p>

<p>
  <a href="#results-at-a-glance">Results</a> ·
  <a href="#test-system">Test system</a> ·
  <a href="#how-we-plan-to-benchmark">Method</a> ·
  <a href="#sharing-results">Share yours</a> ·
  <a href="../README.md">Crux home</a>
</p>

</div>

Can a Radeon RX Vega 56, a 2017 card with 8 GB of HBM2, run a modern open-weight model at a speed you would actually use?

CruxVK builds on llama.cpp and its Vulkan backend. The work covers GPU kernels, quantized inference, memory for the conversation so far (the KV cache), and how a model is split between graphics card and processor.

> [!NOTE]
> The engine's source code is not published yet, so these results cannot be reproduced from this repository alone.

## Results at a glance

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="images/reading-time-dark.svg">
  <img alt="Time to read a long prompt: 32K tokens fell from 1,052 to 218 seconds, and a 130,752-token document from 1,424 to 453 seconds" src="images/reading-time-light.svg" width="760">
</picture>

Shorter is better. These are single runs, and several settings and builds changed between the bars. The tables below give the settings and limits.

## Test system

Ryzen 7 2700, Radeon RX Vega 56 (8 GB), Windows, AMD's proprietary Vulkan driver. The model is Qwen4-35B-A3B Uncensored-AD-IQ2_XS (22.56 GiB in two GGUF files), a mixture-of-experts model that does not fit on the card. Part of it stays in system memory.

## First baseline, December 17, 2026

llama.cpp build 88405c1af (13171), Vulkan, eight CPU threads, five repeats of each test. Values are tokens per second.

| GPU layers | Run | Prompt reading, mean | Prompt reading, median | Writing, mean | Writing, median |
|---|---|---|---|---|---|
| 4 | first | 30.08 | 31.16 | 6.79 | 6.87 |
| 4 | repeat | 38.01 | 40.03 | 7.49 | 7.54 |
| 8 | first | 36.26 | 37.92 | 7.78 | 7.97 |

Prompt reading used 256 tokens and writing used 32. The first four-layer run ranged from 20.25 to 37.05 tokens per second for prompt reading and rose on each repeat, so treat single runs with care. The raw files are in [test_runs](test_runs/).

## Long documents, December 17

The test hides three codes in a long document and asks for them back. Times are single runs.

| Test | Result |
|---|---|
| 32K prompt, first setup (8 GPU layers) | 1,051.7 s to read, all three codes found |
| 32K prompt, combined changes (llama.cpp b13414, 99 GPU layers, 32 expert layers on the processor, microbatch 2,048) | 217.5 s to read, all three codes found. Several settings and the build changed together |
| 130,752-token document, 36 expert layers on the processor, microbatch 512 | 1,424 s to read once |
| Question about that document once loaded | 3.94 s to the first word, 7.85 tokens per second, all three codes found |

## Later experiments, December 18

These come from run reports on the test PC, using development builds that are not published. Their raw files are not in this repository. Runs in different rows are not comparable with each other, because builds, settings and GPU clocks differed.

| Change | Before | After | Settings and limits |
|---|---|---|---|
| Turn off memory-mapped loading (`-lm none`), first request | 60.0 s | 21.9 s | 4K prompt, identical output |
| 1,536 MiB expert cache, writing | 11.6 tok/s | 18.0 tok/s | 34 expert layers on the processor. Output tokens differed from the run without the cache; the 4K retrieval check passed |
| Vega tile size for prompt reading | 19.4 s | 17.2 s | 4K prompt, interleaved runs |
| Speculative decoding (MTP-1, q8_0 draft cache, small draft microbatch), writing | 17.6 to 17.7 tok/s | 19.7 tok/s | 64K context, microbatch 1,024, 64 tokens, identical output, two runs each |
| Reading a full 131K document from nothing | 1,424 s | 453 s | Microbatch 2,048, all three codes found |

Bigger microbatches read prompts faster but leave less room for the expert cache, which slows writing:

| Microbatch | Expert cache | 4K prompt | 8K prompt | Writing |
|---|---|---|---|---|
| 1,024 | 1,536 MiB | 15.0 s | 30.6 s | 18.1 tok/s |
| 2,048 | 1,024 MiB | 12.0 s | 24.7 s | 15.7 tok/s |
| 4,096 | 512 MiB | 10.3 s | 21.6 s | 12.9 tok/s |

Saving a read document and restoring it after a restart took 81.5 s from start to first answer at 131K.

## How we plan to benchmark

This is the plan. The results above do not yet follow all of it.

- **Fixed workloads.** The nine published LocalScore shapes, listed below.
- **Repeats.** Three cold starts and five timed warm runs, reporting the median, range and how many runs were valid.
- **What gets measured.** Prompt reading and writing speed, time to first answer, total time, peak graphics and system memory, and any crashes or timeouts.
- **Answer checks.** Known facts placed at the start, middle and end of long prompts, tests for code, and a 15-minute sustained run.
- **Fair comparisons.** Same card, model, prompts and limits, changing one setting at a time.

<details>
<summary>The nine workload shapes</summary>

<br>

| ID | Prompt tokens | Output tokens | Shape |
|---|---|---|---|
| W01 | 1,024 | 16 | Short extraction or classification |
| W02 | 4,096 | 256 | Longer document Q&A |
| W03 | 2,048 | 256 | Article summary |
| W04 | 2,048 | 768 | Detailed reply |
| W05 | 1,024 | 1,024 | Coding or extended Q&A |
| W06 | 1,280 | 3,072 | Long-form response |
| W07 | 384 | 1,152 | Prompt expansion |
| W08 | 64 | 1,024 | Short prompt, long output |
| W09 | 16 | 1,536 | Generation from a minimal prompt |

</details>

## Sharing results

Reports from a Vega 56 or another older AMD card are welcome. Include the card and its memory, operating system and driver, engine version, model and quantization, context and output lengths, the exact command, and for a failure the relevant log lines.

## Credits

CruxVK builds on [llama.cpp](https://github.com/ggml-org/llama.cpp). The workload shapes come from LocalScore.
