using System;
using System.Linq;
using Godot;

namespace IH.Client;

public partial class Kuzua
{
    private void OpenProductionBook()
    {
        var dialog = new AcceptDialog { Title = "Производственные цепочки", OkButtonText = "Закрыть" };
        var selector = new OptionButton { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        foreach (var type in BuildableSites.Where(t=>RequiredStage(t)<=BaseStage(LocalOwner)))
        {
            string name = NameOf(type);
            if (Recipes.TryGetValue(type, out var recipe)) name += $"  →  {Goods[recipe.Output]}";
            selector.AddItem(name, (int)type);
        }
        var title = Ui.Lbl("", 19, Ui.Gold, true);
        var construction = Ui.Wrap("", 465, 14);
        var recipeLine = Ui.Wrap("", 465, 15);
        var uses = Ui.Wrap("", 465, 14);
        var body = Ui.V(10, selector, title, recipeLine, uses, construction);
        if (LargeWorld) body.AddChild(Ui.Lbl("Джунгли · железо     Пустыня · уголь     Снег · никель",14,Ui.Gold));
        dialog.AddChild(Ui.Card(body, 16, new Color("#283630")));
        selector.Select(Math.Max(0, _selectedSite == null ? 1 : selector.GetItemIndex((int)_selectedSite.Type)));
        selector.ItemSelected += _ => ShowRecipe();
        dialog.Confirmed += dialog.QueueFree;
        dialog.Canceled += dialog.QueueFree;
        AddChild(dialog);
        ShowRecipe();
        dialog.PopupCentered(new Vector2I(520, 286));

        void ShowRecipe()
        {
            var type = (SiteType)selector.GetSelectedId();
            title.Text = NameOf(type);
            construction.Text = $"Стройматериалы · {Amounts(ConstructionMaterials(type))}";
            if (type == SiteType.Port)
            {
                recipeLine.Text = "На берегу после лесопилки · 6 досок → баржа за 15 с.";
                uses.Text = "Склад ↔ верфь переносит выбранный товар. Цех → верфь доставляет продукцию цеха. Отправьте рейс к своей или чужой верфи того же озера.";
                return;
            }
            if (type == SiteType.Watchtower)
            {
                recipeLine.Text = "Нужны казармы · защита базы и торговых путей.";
                uses.Text = "Реагирует на приказы осады, прямого нападения и грабежа в радиусе 155. Мирных путников пропускает.";
                return;
            }
            if (type == SiteType.Barracks)
            {
                recipeLine.Text = "После лесопилки · нанимает лучников, стражей и копейщиков.";
                uses.Text = "Подвозите доски, сталь, инструменты и броню. После развития склада до города выберите казармы для улучшения всей пехоты. Во время учений нанимайте в других казармах.";
                return;
            }
            if (type == SiteType.Farm)
            {
                recipeLine.Text = "Каждая готовая ферма даёт 6 мест для найма.";
                uses.Text = "Рабочие и армия используют общий запас мест.";
                return;
            }
            if (!Recipes.TryGetValue(type, out var recipe))
            {
                recipeLine.Text = "Принимает материалы, служит пунктом отправки и приёма караванов.";
                uses.Text = "Отсюда рабочие снабжают цеха, стройки и набор юнитов.";
                return;
            }
            recipeLine.Text = $"{Amounts(recipe.Input)} → {Goods[recipe.Output]} ×1   /   {recipe.Seconds:0.#} сек.";
            var downstream = Recipes.Where(pair => pair.Value.Input.Any(input => input.Good == recipe.Output))
                .Select(pair => NameOf(pair.Key)).Concat(Units.Values.Where(unit => unit.Cost.Any(cost => cost.Good == recipe.Output))
                    .Select(unit => $"набор: {unit.Name.ToLowerInvariant()}")).ToArray();
            uses.Text = downstream.Length == 0 ? "Можно хранить на складе и отправлять караваном."
                : "Куда отправить · " + string.Join(", ", downstream);
        }

        static string Amounts(CargoNeed[] list) =>
            string.Join(" + ", list.Select(input => $"{Goods[input.Good]} ×{input.Count}"));
    }
}
