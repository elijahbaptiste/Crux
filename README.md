# cruxvk
Vulkan LLM inference for older AMD GPUs

Can a Radeon RX Vega 56 run a frontier open-weight LLM at a speed you’d actually use?

CruxVK is a Vulkan LLM inference project for older AMD GPUs. The first target is the Radeon RX Vega 56, a 2017 card with 8 GB of HBM2. The challenge is to get a modern frontier open-weight model running locally, then show how fast it responds, how much context it can handle, and whether its answers hold up. AMD Vega 56 specifications

CruxDesk
[CruxDesk](app/README.md) is the Windows desktop app for the engine: chat, model downloads, every engine setting as named profiles, memory safety, performance charts and tuning tools. It has not yet been run with a real model.

First Vega 56 baseline
December 17, 2026. Ryzen 7 2700, Radeon RX Vega 56, Vulkan, and eight CPU threads. The build was 88405c1af (13171) with -ngl 4. The tool reports a model size of 22.56 GiB for this split GGUF. The rows below are five repeats each of two independent llama-bench tests.
Test	Mean tok/s	Median tok/s	Range tok/s
pp256 · 256-token prompt processing	30.08	31.16	20.25–37.05
tg32 · 32-token generation	6.79	6.87	6.47–7.10


Prefill sped up on each repeat, from 20.25 to 37.05 tok/s. Generation varied less. We’ll rerun the same configuration to see whether the prefill ramp repeats before comparing engine changes. The next benchmark stage measures first-answer latency, peak memory, sustained generation, and task correctness.


The Vega 56 challenge
The first milestone is a frontier model that can complete a useful workload on the Vega 56, with its time to first answer, sustained generation speed, usable context, and verified task outcomes measured in the same configuration.

CruxVK builds on the existing llama.cpp Vulkan work. The initial experiments focus on GPU kernels and dispatch, quantized inference, KV cache memory, and CPU/GPU placement. Each change gets tested against a pinned baseline on the same card. The study will show which changes made a difference and where the hardware still imposes a limit. llama.cpp Vulkan build documentation
Milestone	Evidence
Load and generate	A successful smoke run, actual device placement, load time, and peak VRAM and system RAM
Run an interactive workload	A fixed prompt and reply budget, first-answer latency, and steady generation speed
Find the usable context limit	Repeated passing runs at the boundary, answers checked against known facts, and the first failed or untested point
Do verified work	First-attempt pass rate and seconds per verified result on held-out tasks


For the flagship study, we’ll set the workload and usability targets before tuning. Results will identify whether the run was GPU-resident, used an intentional CPU/GPU split, or hit paging under memory pressure.
How we benchmark
1. Measure speed with fixed workloads
CruxVK uses the nine published LocalScore workload shapes in the runtime under test. The pilot starts with short extraction, article summarization, and longer document Q&A.
ID	Prompt tokens	Output tokens	Workload shape
W01	1,024	16	Short extraction or classification
W02	4,096	256	Longer document Q&A
W03	2,048	256	Article summarization
W04	2,048	768	Detailed reply
W05	1,024	1,024	Coding or extended Q&A
W06	1,280	3,072	Long-form response
W07	384	1,152	Prompt expansion
W08	64	1,024	Short prompt, long output
W09	16	1,536	Generation from a minimal prompt


The default run uses three cold starts and five timed warm trials per workload and configuration. The main warm comparison keeps the model loaded and starts each request with fresh prompt state. It reports the median, range, and counts of valid and attempted runs.
Metric	What readers will see
Prefill and decode	Input processing and output generation rates in tokens/sec
Responsiveness	Time to first generated payload, time to first answer text, and total request time
Memory	Peak observed GPU and system memory, with context size and device placement
Stability	Sustained speed, completed runs, and any timeouts, crashes, or out-of-memory failures


For reasoning models, an early reasoning payload can precede the answer. The report includes both timing points when the runtime exposes them. Any native LocalScore result will carry the tool version and its own export.
2. Stress the card and check the answers
We start with a small fit test, raise context in steps, and repeat the boundary case. A 15-minute sustained run checks whether throughput holds as the card warms up and whether memory use climbs across requests.

Long-context cases put known facts near the beginning, middle, and end of a prompt. Coding cases use tests, data tasks use known outputs, and grounded Q&A checks both the answer and the evidence it cites. We keep the first response and record retries and failures.

Seconds per verified result counts the time spent on every attempt, including failures and retries, then divides by the number of tasks that passed. That tells us whether a faster configuration actually gets more useful work done.
3. Compare changes on the same setup
For each engine comparison, the baseline and candidate use the same GPU, model file and quantization, prompt fixtures, context limit, and sampling budget. We change one engine setting at a time when testing an individual optimization. A comparison that changes several settings identifies the complete configurations on both sides.

The project-wide protocol will live at docs/Local-AI-Benchmarking-Framework.md.
Reproduce a result
Published studies will live under studies/vega56/. Each result will point to its dated run folder and include the following files.
File	What it contains
manifest.yaml	Exact build and launch commands, engine and upstream commits, model digest, OS and driver, runtime settings, and trial protocol
trials.jsonl	Actual token counts, timing samples, finish status, and references to available logs and telemetry
summary.csv	Baseline and candidate metrics with repeat counts and spread
task-scores.csv	First-attempt outcomes, retries, elapsed time, and the checks used to verify each task


Contribute
Running local models on a Vega 56 or another older AMD card? Hardware reports are welcome. Include your GPU and VRAM, OS and driver, engine commit, model and quantization, actual context and output lengths, and the exact command. For a failure, include the first failing workload and the relevant log excerpt.
Credits
CruxVK builds on llama.cpp and its Vulkan backend. The fixed inference workloads come from LocalScore.

License
CruxVK's own code is under the [MIT + No Capture License (MITNC-1.1)](LICENSE). It gives MIT-style rights to everyone except Excluded Parties: AI companies (and those acting for them) whose conduct meets the license's tests, such as restricting research with their public models or offering frontier models only to selected partners. It names no company. The code is source-available, not open source. llama.cpp and other third-party parts keep their own licenses.
