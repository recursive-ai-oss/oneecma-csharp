#!/usr/bin/env bash
# Downloads the pinned third-party scripts the benchmarks run, verifies each archive's SHA-256
# and unpacks it. Nothing is committed: the scripts are published npm packages (all MIT) that
# the benchmarks execute as data.
#
#   lodash, moment, date-fns, d3, three, mathjs, marked, highlight.js (cdn-assets)
#                        utility, date, data, maths and text workloads
#   react, react-dom, scheduler, vue, preact
#                        server rendering, and client rendering into a small DOM stand-in of ours
#   Octane              the published benchmark programs only, file by file at a pinned commit;
#                        their licences are in each file's header
#
# Large bundles for measuring how fast source loads (`load` in the benchmark program): monaco-editor
# 0.52.2 (MIT), mermaid 11.4.1 (MIT), echarts 5.6.0 (Apache-2.0), three 0.160.1 (MIT), d3 7.9.0 (ISC).
#
# Destination: $ONEECMA_BENCH_INPUTS if set, else ${ONEECMA_HOME:-$HOME/oneecma}/bench-inputs.
set -euo pipefail
dest="${ONEECMA_BENCH_INPUTS:-${ONEECMA_HOME:-$HOME/oneecma}/bench-inputs}"
work="$(mktemp -d "${TMPDIR:-/tmp}/bench-inputs.XXXXXX")"
trap 'rm -rf "$work"' EXIT

# name  version  sha256-of-the-registry-tarball
entries=(
  "lodash 4.18.1 696942c2a488c9d7428e9ca5f12ccf03b52de01dcdbfe4d4751d392f0491ae16"
  "react 19.3.1 56936913918dcf1f7a6fe58784e79df54b18200a88655ce809cf5e9c4ef871aa"
  "react-dom 19.3.1 8b49975821eec6311e00d2b3f4b8337923253c876517388a33f9839c61ab262e"
  "preact 11.0.2 b9dca8d7eb0e758a65fb2f9e41cf284142065b6d6337a3367d15c906a6f892dc"
  "monaco-editor 0.52.2 c280cdcf0b0c13d1a2bf01af958d4387ed06d7f6c918401d00c4adcae1bc72b6"
  "mermaid 11.4.1 ec7b61b391aaa24bf666fd20e48d0a626eeb4a95b95bc6b3016a122d7f0bc2af"
  "echarts 5.6.0 e1b82487dd7f8d9f0438eec1f1433051148e0095ac7a15d4db890afda45cf610"
  "three 0.160.1 d462f9bb4a53d0a75f5ebba49ec1c69847f166cd1bd6cbfdd98ce0b5b7988609"
  "d3 7.9.0 7e36605710a2ba54846797c8c6d888911341b215ae53257dc32a49a0b824355e"
  "scheduler 0.28.0 302995d590e3c0a11eeb40d1d0f299c1df1800135d599d85cdd5faeb614f32d6"
  "vue 3.5.48 2c712a9044916d182c210200db6d548ba487c602f6ebb186ef8bc2111aaf85a0"
  "marked 18.4.2 87595069257039c0e0930d33d33db2a85dc94fe90035d3ee177832425b99d9df"
  "@highlightjs/cdn-assets 11.13.0 8e4c711599f5dc4fb4000ab3c3d4fe5ae6d5057405c7e8f99eea7850fa8c3f8c"
  "d3 7.9.2 f0c1d2c2479907a6e3265370d0fd715f7aef0f561cdd2b415df385ba7df9d1aa"
  "three 0.188.0 6a831e501974e52888e996ef7f02dd6e4d964e469717f3171249a14049d8b8d9"
  "moment 2.31.0 efddf549c13aa7cf270f573d9c464978ab0810c0652673ae6af1189bb56ab3f8"
  "date-fns 4.4.0 eb106d1e9276213d6144b221c103e4abb7d92186734f7505f5a3860427b41a06"
  "mathjs 15.3.0 5afde30558803961804d13fdfc9cf2dce914cf57c24fa29852ae1d3fffe4c433"
)

mkdir -p "$dest"
for e in "${entries[@]}"; do
  read -r name version sha <<<"$e"
  base="${name##*/}"
  target="$dest/$base-$version"
  if [ -f "$target/.fetched-ok" ]; then echo "$name $version already present"; continue; fi
  curl -fsSL -o "$work/$base.tgz" "https://registry.npmjs.org/$name/-/$base-$version.tgz"
  actual="$(sha256sum "$work/$base.tgz" | cut -d' ' -f1)"
  if [ "$actual" != "$sha" ]; then
    echo "$name $version: checksum mismatch (expected $sha, got $actual)" >&2; exit 1
  fi
  rm -rf "$target"; mkdir -p "$target"
  tar xzf "$work/$base.tgz" -C "$target" --strip-components=1
  touch "$target/.fetched-ok"
  echo "$name $version ok ($sha)"
done

# Octane: the benchmark programs, one file at a time.
octane_commit=570ad1ccfe86e3eecba0636c8f932ac08edec517
octane_dir="$dest/octane-570ad1c"
octane=(
  "base.js 216612c2e7096a02b3e52b57e9cf9351bbaf180d60938d5c60b85fd756232733"
  "richards.js 1246a64a24b931158bf01c24640343259fa74b0226e73bad630bd1f686aa0fa7"
  "deltablue.js 6c4784e82f3e8f5c18306d289653d08b17b38838f1bac16b38611d7318fa5a36"
  "crypto.js b01b6b3fe534327fdef05131162927bc5508f100a3208e185d0c5a4efb200a39"
  "raytrace.js 64b8ff90969966dd69659100e28754976dfc3e9a4f8ee55b9232f974c66ed08c"
  "earley-boyer.js 8dd28a505f7e705642f86816232b012fd3c770ec8afc9f719ce89ce772dab347"
  "regexp.js a292d6047900c5296ea9e2628453832cc3bfe397e49fddade8aff7b5876c8263"
  "splay.js f9a6a60d8f205908f5542ad1180abc1902dcdab3dcb4278017c5ce179ee123f7"
  "navier-stokes.js 27926de809451c60b0c49a4185c08f97081310d0db166a30c1d202fb656556a2"
  "pdfjs.js ced89e66a178a4b63a69ea33fc6f47d405bf9bd379817be25f060a4b2dcce351"
  "mandreel.js fc4a9516e8899bb33df63a69db30797959a138d33233e9fb1ccc57cb91dcd164"
  "gbemu-part1.js 67ae8c639b7acc5ebbcf0995c8b68821251a629f72c604e74cae8526c8e85965"
  "gbemu-part2.js acd923e085cf70fce8a15b1420d1fa489bd8315e4a8c066775aeaa7104e609d3"
  "code-load.js 32fd38d49bb8794b40e947c70c0c51276bfc2588833a8451a25b1b2bfccad96c"
  "box2d.js 83b10c280f004e7b156a9e04d09ce4109892ea92788f7c6c963f7fadf29c7bd4"
  "zlib.js d8c4bca32e84b38f573d3ee50a38b194afc9fb4e2f79754d952524bff01a898c"
  "zlib-data.js b8d093321289574f36116e933e2b3b211bb98df9fe3e761ffb1be550d0e82aed"
  "typescript.js fbc5ec16d9c60b1bdcca7e7b9f66fba2fe46c0e04da64088203052e47922ff21"
  "typescript-input.js e23d2fe7b3df9dc069c720ab3fb112006c235d0eb416556ecde7c3a2766a0396"
  "typescript-compiler.js 9e99fe0ddfe48a2462eca622ade1e1ddd13bf49f8e461a6c53463bbbc1d5363a"
)
mkdir -p "$octane_dir"
for e in "${octane[@]}"; do
  read -r file sha <<<"$e"
  if [ -f "$octane_dir/$file" ] && [ "$(sha256sum "$octane_dir/$file" | cut -d' ' -f1)" = "$sha" ]; then continue; fi
  curl -fsSL -o "$work/$file" "https://raw.githubusercontent.com/chromium/octane/$octane_commit/$file"
  actual="$(sha256sum "$work/$file" | cut -d' ' -f1)"
  if [ "$actual" != "$sha" ]; then
    echo "octane $file: checksum mismatch (expected $sha, got $actual)" >&2; exit 1
  fi
  mv "$work/$file" "$octane_dir/$file"
done
echo "octane ${octane_commit:0:7} ok"
