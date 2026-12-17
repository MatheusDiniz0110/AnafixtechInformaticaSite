/* Comportamentos do site público.
   - Cabeçalho: depois de rolar, a faixa fina some e o menu ganha sombra.
   - Abertura: a trama de pontos anda mais devagar que a página (paralaxe leve).
   - Entrada em sequência dos blocos marcados com [data-revela] quando aparecem na tela.
   Tudo respeita "reduzir movimento" do sistema. */
(function () {
    var raiz = document.documentElement;
    var topo = document.querySelector('.topo');
    var abertura = document.querySelector('.abertura');
    var reduzirMovimento = window.matchMedia('(prefers-reduced-motion: reduce)').matches;

    // Altura do cabeçalho, usada por elementos fixos logo abaixo dele (ex.: barra do catálogo).
    function medirTopo() {
        if (topo) {
            raiz.style.setProperty('--altura-topo', topo.offsetHeight + 'px');
        }
    }

    var agendado = false;

    function aoRolar() {
        if (agendado) {
            return;
        }

        agendado = true;
        window.requestAnimationFrame(function () {
            var y = window.scrollY;

            if (topo) {
                var rolado = y > 24;
                if (rolado !== topo.classList.contains('topo--rolado')) {
                    topo.classList.toggle('topo--rolado', rolado);
                    // A faixa fina anima a altura; mede de novo quando a transição termina.
                    window.setTimeout(medirTopo, 280);
                }
            }

            if (abertura && !reduzirMovimento && y < abertura.offsetHeight + 200) {
                abertura.style.setProperty('--paralaxe', (y * 0.3).toFixed(1) + 'px');
            }

            agendado = false;
        });
    }

    medirTopo();
    aoRolar();
    window.addEventListener('scroll', aoRolar, { passive: true });
    window.addEventListener('resize', medirTopo);

    // Entrada em sequência: os filhos de [data-revela] sobem um após o outro, uma única vez.
    var blocos = document.querySelectorAll('[data-revela]');
    if (reduzirMovimento || !('IntersectionObserver' in window) || blocos.length === 0) {
        return;
    }

    raiz.classList.add('com-revela');

    var observador = new IntersectionObserver(function (entradas) {
        entradas.forEach(function (entrada) {
            if (!entrada.isIntersecting) {
                return;
            }

            Array.prototype.forEach.call(entrada.target.children, function (filho, i) {
                filho.style.transitionDelay = (i * 90) + 'ms';
            });
            entrada.target.classList.add('revelado');
            observador.unobserve(entrada.target);
        });
    }, { rootMargin: '0px 0px -12% 0px' });

    blocos.forEach(function (bloco) {
        observador.observe(bloco);
    });
})();
