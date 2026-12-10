# Формулы KEI для XMLRiver

Формулы используют частоту по своей маске `["!"]` и число дней с данными в окне последних 12 полных календарных месяцев. Выражение `30.4375 * XRYearMask / XRYearMaskDays` переводит сумму за известные дни в среднемесячный спрос. [Системные имена колонок](README.md#системные-имена-колонок-для-формул-kei) · [Справка Key Collector по KEI](https://www.key-collector.ru/docs/tools/kei/)

## 1. Конкуренция фразы

Среднемесячный спрос относительно числа главных страниц и заголовков с фразой в топе. Чем выше балл, тем больше спроса на единицу конкуренции по этим признакам.

```text
(30.4375 * Module_XMLRiverNew_FrequencyGrid.XRYearMask / Module_XMLRiverNew_FrequencyGrid.XRYearMaskDays) / (2 + Module_SERP_Yandex.MainPagesCount + Module_SERP_Yandex.TitlesWithKeywordFoundCount)
```

## 2. Эффективность фразы

Квадрат балла «Конкуренция фразы» со штрафом за объём выдачи относительно спроса. В штрафе главные страницы имеют двойной вес. Итоговый балл умножается на 100.

```text
100.0 * ((30.4375 * Module_XMLRiverNew_FrequencyGrid.XRYearMask / Module_XMLRiverNew_FrequencyGrid.XRYearMaskDays) / (2 + Module_SERP_Yandex.MainPagesCount + Module_SERP_Yandex.TitlesWithKeywordFoundCount)) * ((30.4375 * Module_XMLRiverNew_FrequencyGrid.XRYearMask / Module_XMLRiverNew_FrequencyGrid.XRYearMaskDays) / (2 + Module_SERP_Yandex.MainPagesCount + Module_SERP_Yandex.TitlesWithKeywordFoundCount)) * (1 - ((1 + 2 * Module_SERP_Yandex.MainPagesCount + Module_SERP_Yandex.TitlesWithKeywordFoundCount) * Module_SERP_Yandex.DocsCount) / (1000.0 * (30.4375 * Module_XMLRiverNew_FrequencyGrid.XRYearMask / Module_XMLRiverNew_FrequencyGrid.XRYearMaskDays) * (1 + (30.4375 * Module_XMLRiverNew_FrequencyGrid.XRYearMask / Module_XMLRiverNew_FrequencyGrid.XRYearMaskDays) / 12.0) + ((1 + 2 * Module_SERP_Yandex.MainPagesCount + Module_SERP_Yandex.TitlesWithKeywordFoundCount) * Module_SERP_Yandex.DocsCount)))
```

## 3. Спрос с учётом позиции

Баллы выше у востребованных фраз, по которым сайт ближе к первому месту. Логарифмы сглаживают разницу между значениями.

```text
LOG((30.4375 * Module_XMLRiverNew_FrequencyGrid.XRYearMask / Module_XMLRiverNew_FrequencyGrid.XRYearMaskDays + 1); 2) / (LOG((Module_SERP_Position_Yandex.Position + 1); 2) + 0.01)
```

## 4. Прогноз трафика на текущей позиции

Ожидаемое число переходов в месяц. В этой оценочной модели CTR равен 10% на 1-м месте, 5% на 2-м и 1% на 10-м.

```text
(30.4375 * Module_XMLRiverNew_FrequencyGrid.XRYearMask / Module_XMLRiverNew_FrequencyGrid.XRYearMaskDays) * 0.1 / Module_SERP_Position_Yandex.Position
```
