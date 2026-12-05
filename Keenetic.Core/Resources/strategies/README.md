# Каталог стратегий

`catalog.json` и списки `ipset_*.list` взяты из проекта
[nfqws/nfqws-keenetic-web](https://github.com/nfqws/nfqws-keenetic-web)
(каталог `web/public/strategies/`), лицензия MIT.

* `catalog.json` — 28 пресетов стратегий (`presets`) и пресет по умолчанию (`defaultPreset`);
  поле `revision` указывает коммит upstream, из которого взят каталог.
* `ipset_*.list` — списки домён/подсетей, на которые ссылаются пресеты; при сохранении конфига
  приложение догружает отсутствующие на роутере списки в `/opt/etc/nfqws2/lists/`.

Обновление: заменить файлы актуальной версией из upstream и пересобрать `Keenetic.Core`
(файлы включаются как `EmbeddedResource`).
