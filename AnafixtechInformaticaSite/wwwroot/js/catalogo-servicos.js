/* Catálogo de serviços: busca, filtro por categoria e ordenação.
   O estado fica no endereço (?categoria=, ?busca=, ?ordem=), então o link
   copiado abre o catálogo do mesmo jeito para quem recebe. */
(function () {
    var filtros = document.querySelectorAll('#filtro-tabs .filtro');
    var servicos = Array.prototype.slice.call(document.querySelectorAll('#lista-servicos .servico'));
    var grupos = document.querySelectorAll('#lista-servicos [data-grupo]');
    var listaPlana = document.getElementById('lista-plana');
    var busca = document.getElementById('busca-servicos');
    var ordem = document.getElementById('ordem-servicos');
    var resultado = document.getElementById('resultado-servicos');
    var semResultados = document.getElementById('sem-resultados');

    if (!busca || servicos.length === 0) {
        return;
    }

    // Guarda onde cada serviço mora, para devolvê-lo ao grupo ao voltar para "Por categoria".
    servicos.forEach(function (item) {
        item._grupoOriginal = item.parentNode;
        item._proximoOriginal = item.nextElementSibling;
    });

    var estado = { categoria: 'Todos', termo: '', ordem: 'categoria' };

    function normalizar(texto) {
        return (texto || '').toLowerCase().normalize('NFD').replace(/[̀-ͯ]/g, '');
    }

    function preco(item) {
        var valor = parseFloat(item.dataset.preco);
        return isNaN(valor) ? null : valor;
    }

    // "Sob consulta" (sem preço) vai sempre para o fim, nas duas ordens de preço.
    var comparadores = {
        'menor-preco': function (a, b) {
            var pa = preco(a), pb = preco(b);
            if (pa === null) return pb === null ? 0 : 1;
            if (pb === null) return -1;
            return pa - pb;
        },
        'maior-preco': function (a, b) {
            var pa = preco(a), pb = preco(b);
            if (pa === null) return pb === null ? 0 : 1;
            if (pb === null) return -1;
            return pb - pa;
        },
        'nome': function (a, b) {
            return a.dataset.nome.localeCompare(b.dataset.nome, 'pt-BR');
        }
    };

    function aplicarOrdem() {
        var plana = estado.ordem !== 'categoria' && listaPlana && comparadores[estado.ordem];

        if (plana) {
            servicos.slice().sort(comparadores[estado.ordem]).forEach(function (item) {
                listaPlana.appendChild(item);
            });
        } else {
            // Devolve na ordem inversa para que cada "próximo irmão" já esteja no lugar.
            servicos.slice().reverse().forEach(function (item) {
                var proximo = item._proximoOriginal;
                item._grupoOriginal.insertBefore(item, proximo && proximo.parentNode === item._grupoOriginal ? proximo : null);
            });
        }

        if (listaPlana) {
            listaPlana.hidden = !plana;
        }

        return !!plana;
    }

    function atualizarEndereco() {
        var params = new URLSearchParams(window.location.search);

        function definir(chave, valor, padrao) {
            if (valor && valor !== padrao) {
                params.set(chave, valor);
            } else {
                params.delete(chave);
            }
        }

        definir('categoria', estado.categoria, 'Todos');
        definir('busca', busca.value.trim(), '');
        definir('ordem', estado.ordem, 'categoria');

        var consulta = params.toString();
        window.history.replaceState(null, '', window.location.pathname + (consulta ? '?' + consulta : '') + window.location.hash);
    }

    function aplicar() {
        var plana = aplicarOrdem();
        var visiveis = 0;

        servicos.forEach(function (item) {
            var daCategoria = estado.categoria === 'Todos' || item.dataset.categoria === estado.categoria;
            var doTexto = estado.termo === '' || normalizar(item.dataset.busca).indexOf(estado.termo) !== -1;
            var mostrar = daCategoria && doTexto;

            item.hidden = !mostrar;
            if (mostrar) {
                visiveis++;
            }
        });

        grupos.forEach(function (grupo) {
            grupo.hidden = plana || grupo.querySelector('.servico:not([hidden])') === null;
        });

        if (resultado) {
            resultado.textContent = visiveis + (visiveis === 1 ? ' serviço' : ' serviços');
        }

        if (semResultados) {
            semResultados.hidden = visiveis !== 0;
        }

        atualizarEndereco();
    }

    function marcarFiltro(nome) {
        var achou = false;

        filtros.forEach(function (botao) {
            var ativo = botao.dataset.filtro === nome;
            achou = achou || ativo;
            botao.classList.toggle('ativo', ativo);
            botao.setAttribute('aria-pressed', ativo ? 'true' : 'false');
        });

        estado.categoria = achou ? nome : 'Todos';
        if (!achou) {
            marcarFiltro('Todos');
        }
    }

    filtros.forEach(function (botao) {
        botao.addEventListener('click', function () {
            marcarFiltro(botao.dataset.filtro);
            aplicar();
        });
    });

    busca.addEventListener('input', function () {
        estado.termo = normalizar(busca.value.trim());
        aplicar();
    });

    if (ordem) {
        ordem.addEventListener('change', function () {
            estado.ordem = ordem.value;
            aplicar();
        });
    }

    // Estado inicial a partir do endereço.
    var inicial = new URLSearchParams(window.location.search);

    marcarFiltro(inicial.get('categoria') || 'Todos');

    if (inicial.get('busca')) {
        busca.value = inicial.get('busca');
        estado.termo = normalizar(busca.value.trim());
    }

    if (ordem && comparadores[inicial.get('ordem')]) {
        ordem.value = inicial.get('ordem');
        estado.ordem = ordem.value;
    }

    aplicar();
})();
