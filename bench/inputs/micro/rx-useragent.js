// User-agent sniffing: many test() calls that mostly fail.
function run() {
  const agents = [
    'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/128.0.0.0 Safari/537.36 Edg/128.0.0.0',
    'Mozilla/5.0 (iPhone; CPU iPhone OS 17_5 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.5 Mobile/15E148 Safari/604.1',
    'Mozilla/5.0 (X11; Linux x86_64; rv:130.0) Gecko/20100101 Firefox/130.0',
    'Mozilla/5.0 (Linux; Android 14; SM-S918B) AppleWebKit/537.36 (KHTML, like Gecko) SamsungBrowser/25.0 Chrome/121.0.0.0 Mobile Safari/537.36',
  ];
  const tests = [/edg(?:e|a|ios)?\//i, /opr\/|opera/i, /samsungbrowser/i, /firefox|fxios/i, /chrome|crios/i, /safari/i, /msie |trident\//i,
    /android/i, /ipad|iphone|ipod/i, /windows nt (\d+\.\d+)/i, /mac os x/i, /mobile/i, /(?:bot|crawler|spider)/i, /version\/(\d+)/i];
  let bits = 0;
  for (let i = 0; i < 400; i++)
    for (const ua of agents)
      for (let j = 0; j < tests.length; j++) if (tests[j].test(ua)) bits += j + 1;
  return String(bits);
}
run();
