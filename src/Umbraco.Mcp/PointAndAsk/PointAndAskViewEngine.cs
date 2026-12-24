using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewEngines;
using Umbraco.Cms.Core.Models.Blocks;
using Umbraco.Cms.Core.Models.PublishedContent;

namespace Umbraco.Mcp.PointAndAsk;

/// <summary>
/// Writes a comment before and after the view of each block, so the chat knows which section a place is in without any
/// change to the site's views. Only on a page for somebody who may use Point &amp; ask. Blocks in rich text don't pass through here.
/// </summary>
internal sealed class PointAndAskViewEngine(ICompositeViewEngine inner, IHttpContextAccessor http) : ICompositeViewEngine
{
    public IReadOnlyList<IViewEngine> ViewEngines => inner.ViewEngines;

    public ViewEngineResult FindView(ActionContext context, string viewName, bool isMainPage) =>
        WithComments(inner.FindView(context, viewName, isMainPage), isMainPage);

    public ViewEngineResult GetView(string? executingFilePath, string viewPath, bool isMainPage) =>
        WithComments(inner.GetView(executingFilePath, viewPath, isMainPage), isMainPage);

    private ViewEngineResult WithComments(ViewEngineResult result, bool isMainPage) =>
        result.Success && !isMainPage && PointAndAskRequest.IsActive(http.HttpContext)
            ? ViewEngineResult.Found(result.ViewName, new CommentedView(result.View))
            : result;

    private sealed class CommentedView(IView inner) : IView, IDisposable
    {
        /// <summary>Holds the block that is being written, so a block that passes through two views is one section.</summary>
        private static readonly object OpenBlock = new();

        public string Path => inner.Path;

        public async Task RenderAsync(ViewContext context)
        {
            IDictionary<object, object?> items = context.HttpContext.Items;
            items.TryGetValue(OpenBlock, out object? open);
            if (context.ViewData.Model is not IBlockReference<IPublishedElement, IPublishedElement> { Content: { } block }
                || block.Key.Equals(open))
            {
                await inner.RenderAsync(context);
                return;
            }

            await context.Writer.WriteAsync($"<!--umb {block.Key:D} {block.ContentType.Alias}-->");
            items[OpenBlock] = block.Key;
            try
            {
                await inner.RenderAsync(context);
            }
            finally
            {
                items[OpenBlock] = open;
            }

            await context.Writer.WriteAsync("<!--/umb-->");
        }

        public void Dispose() => (inner as IDisposable)?.Dispose();
    }
}
