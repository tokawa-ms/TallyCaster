const language = document.documentElement.lang;
const english = language === 'en';

window.$docsify = {
  name: 'TallyCaster',
  nameLink: '#/',
  loadSidebar: true,
  auto2top: true,
  subMaxLevel: matchMedia('(max-width: 640px)').matches ? 0 : 2,
  skipLink: english ? 'Skip to content' : '本文へ移動',
  search: {
    namespace: `tallycaster-${language}-0.3.4`,
    placeholder: english ? 'Search the guide' : 'ガイド内を検索',
    noData: english ? 'No results found' : '一致する項目がありません',
    depth: 2
  },
  plugins: [
    (hook, vm) => {
      hook.doneEach(() => {
        const edition = document.createElement('div');
        edition.className = 'guide-edition';
        const link = document.createElement('a');
        link.lang = link.hreflang = english ? 'ja' : 'en';
        link.textContent = english ? '日本語' : 'English';
        // Chapter names match across languages, but heading anchors do not.
        const chapter = vm.route.path.startsWith('/vendor/') ? '/' : vm.route.path;
        link.href = (english ? '../#' : 'en/#') + chapter;
        edition.append(link);
        const article = document.querySelector('.markdown-section');
        article.prepend(edition);
        const heading = article.querySelector('h1')?.textContent.trim();
        if (heading) document.title = heading.includes('TallyCaster') ? heading : `${heading} · TallyCaster`;
      });
    }
  ]
};
