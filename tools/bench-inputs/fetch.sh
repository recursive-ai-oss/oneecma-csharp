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
#   echarts, plotly.js-dist-min, babylonjs, typescript
#                        multi-megabyte bundles, to time loading alone
#   JetStream            seven ES2015+ programs, file by file at a pinned commit; their licences are in each file's header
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
  "echarts 6.1.0 681aff88cc1038c3fa941a3a53d1b177a52250b05335efc607d6105ae13be481"
  "plotly.js-dist-min 4.3.1 ad1696d45cd38eae47fc3a907bc14de86de9a48bbaccc32d73925bb32c1a33bb"
  "babylonjs 9.40.0 117ca29c5737d01fcc4b087952782830e1f67c423b8885f3a105985523b3f0de"
  "typescript 5.9.3 10e108c9cf7d5f2879053dff18515fb405abf2ccef63eaaf017d9c571687a1d3"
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

# JetStream: the programs themselves, one file at a time (the repository holds benchmarks, not an engine).
jetstream_commit=19027ebd82a40f3a39ab2b3c1ef5ad87118d4147
jetstream_dir="$dest/jetstream-19027eb"
jetstream=(
  "ARES-6/Air/liveness.js 81e52bf063d79e48fa488ec23b9d563d620aa6f0a4ad00efa92ab3b00db06333"
  "ARES-6/Air/insertion_set.js a7cb3518ad3cfcca078d75a8878ed3202e51f51f6dad6dbb16c6f9456713258e"
  "ARES-6/Air/allocate_stack.js 0ab0c01c95a7666f3d2682640b13a5b27a4185d857058b8abc3ccf7426b45dc2"
  "ARES-6/Air/payload-gbemu-executeIteration.js cb57af686185d57ca648ad8aff45a02c960953edfcbab9354ba3777d4bde273d"
  "ARES-6/Air/payload-imaging-gaussian-blur-gaussianBlur.js 80ca02a4a2fa27a2560930fd41e563f65ce1838001735739d9fc3dc8446e8133"
  "ARES-6/Air/payload-airjs-ACLj8C.js 913a8cd46be83fd80245a462f852d9ed19e812a1b3bc741785dfda5a26332ea0"
  "ARES-6/Air/payload-typescript-scanIdentifier.js a87efc1491dfd0ee4f6cdadd7cf5903bda625002848bfcad66ff867224f6cd7f"
  "ARES-6/Air/benchmark.js 2a7f2a400f346c5dd98defbe39e0dfd09ae41293bf4a0b7eeabfcb93e3edf9bc"
  "ARES-6/Air/arg.js ddd98b25fb70d0f0857d94263f625210c393f44835e4a522f2d4d344307e1405"
  "ARES-6/Air/basic_block.js 00a06422b6859026397ea5d77653cfcc37c5eb488866ba517e3198d0ba093f1b"
  "ARES-6/Air/code.js e007f72755abb205c6968fa38b2754a3b5a2cb3f8f8867f4c4e1274bf6d396dc"
  "ARES-6/Air/custom.js 2d9d90e80e159a458535ad3c81a1b8b252f18a1d6f965bb4e85f9940c6dfb00c"
  "ARES-6/Air/frequented_block.js c2ff858e569bbd782a1a339db4a6327e881922e1357bc32d6c852ebad34c4b0d"
  "ARES-6/Air/inst.js 10a4988e35469cfa035b3a390f386bd30bad7e2caa675c1281ddff2654d56d69"
  "ARES-6/Air/opcode.js 17f7d6d5d80262abd94f379d76172004ad10bb188a27d22cb9495f81b43510c7"
  "ARES-6/Air/reg.js 530bba7c406b8d0be83a4e03e42d29508e0a5e0795c4c5938fe5066532c326b9"
  "ARES-6/Air/stack_slot.js 0e7078e3113280531ee53a8e42823f090feb8c189279f7a18956038bc8fcc737"
  "ARES-6/Air/symbols.js 3b8fe7565e0f22f2abbf0743fb6767b2faf8683554c7d20deddf2f19ce72f205"
  "ARES-6/Air/tmp.js 251a6cfdad40edc68e43dc1ab377ce39798aa8028ec0b41754ebe0d5238d36f8"
  "ARES-6/Air/tmp_base.js 7fe4076e74eaf3bc8b0c91b83610d1cd1813e7bbe59ee4f864fdc19ac998effe"
  "ARES-6/Air/util.js 3911b86a3adcb1626ca342e1b88d5ba8e2e3a928b96fada9f4f0edd6db1dd991"
  "ARES-6/Basic/ast.js 74d9ef1e653529fa6ed8af3dead3eef60884b18ac2342baed6a6260b3b069f58"
  "ARES-6/Basic/basic.js d4e259178479935179ed93e9bd93994d9f9700c2ca4bf79411c0ca0fd2b5e4eb"
  "ARES-6/Basic/benchmark.js f01ad378dc58c2dceb2ef849c405e81f85dcc29d8d1fbd99285d7b437256c8ba"
  "ARES-6/Basic/caseless_map.js 066a79a357b78f69fbe957cae2c748dee63e2ec3c5bc170231f3602c8b83a154"
  "ARES-6/Basic/lexer.js c27e8fbad0a905babc7b0ca2556e29da7b0b07c01c9816a8c2af448d02f1c041"
  "ARES-6/Basic/number.js 3fc33c6a28f64175a7dc7a75832228a990e3a2b334efbf4565103f238c8a13dd"
  "ARES-6/Basic/parser.js 1164543f49a46d7b53c3452bfe7119f319b07577b711bfbb2c4cb8cb740af3c6"
  "ARES-6/Basic/random.js 698e82259e7438a5a6d8ddba1a4db4a43bde5b5d19e9a3e04e059678a77d4600"
  "ARES-6/Basic/state.js c6bf475060683bb9ffda5cd1e2730f35ab4b94c438e75db93b843e45b60c591f"
  "ARES-6/ML/benchmark.js 6ec3d2b08069c19c1ec68d7234b602eb5b2a4997ec15c7393d911bf34a1d437b"
  "ARES-6/ML/index.js 4e7af941450aec5b8e2c76a1aec2cd528d2adaf239efd8017f276c72409ced15"
  "async-fs/async-file-system.js 616054f7bd12140b942795f81fd103866aa6b654fcb10e11bfa4ade34df5cb06"
  "hash-map/hash-map.js 9789c4d06f12ee4e4836c669b5515a40c6caaf5e9321c08da548740225fb46fb"
  "lazy-collections/lazy-collections.js 5d3770b3efb1ecf2f9df6152f9231808a6021f91cf913f68c67a7c5b95ed00eb"
  "raytrace-private-class-fields/raytrace-private-class-fields.js 9b9871835860f514f3a532d16a527f4de38852cadadf2ea04cf39b1067e32da4"
)
for e in "${jetstream[@]}"; do
  read -r file sha <<<"$e"
  target="$jetstream_dir/$file"
  if [ -f "$target" ] && [ "$(sha256sum "$target" | cut -d' ' -f1)" = "$sha" ]; then continue; fi
  curl -fsSL -o "$work/jetstream.js" "https://raw.githubusercontent.com/WebKit/JetStream/$jetstream_commit/workloads/$file"
  actual="$(sha256sum "$work/jetstream.js" | cut -d' ' -f1)"
  if [ "$actual" != "$sha" ]; then
    echo "jetstream $file: checksum mismatch (expected $sha, got $actual)" >&2; exit 1
  fi
  mkdir -p "$(dirname "$target")"
  mv "$work/jetstream.js" "$target"
done
echo "jetstream ${jetstream_commit:0:7} ok"
