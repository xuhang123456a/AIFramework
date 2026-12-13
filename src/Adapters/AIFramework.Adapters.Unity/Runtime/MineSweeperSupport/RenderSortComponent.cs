#nullable enable
using UnityEngine;
using UnityEngine.Rendering;

public enum RenderSortType
{
    Canvas = 1,
    Spine,
    Renderer,
}

public class RenderSortComponent : MonoBehaviour
{
    /// <summary>参考目标渲染方式。</summary>
    public RenderSortType targetRenderType = RenderSortType.Canvas;

    public GameObject? target;

    private Renderer? _targetRenderer;
    private Canvas? _targetCanvas;

    public int offset;

    private SortingGroup? _sortingGroup;
    private Canvas? _canvas;

    private void Start()
    {
        _canvas = gameObject.GetComponent<Canvas>();
        _sortingGroup = gameObject.GetComponent<SortingGroup>();

        if (target == null)
        {
            return;
        }

        if (targetRenderType == RenderSortType.Spine || targetRenderType == RenderSortType.Renderer)
        {
            _targetRenderer = target.GetComponent<Renderer>();
        }
        else
        {
            _targetCanvas = target.GetComponentInParent<Canvas>();
        }
    }

    private void Update()
    {
        if (_sortingGroup != null)
        {
            if (_targetCanvas != null && _sortingGroup.sortingOrder != _targetCanvas.sortingOrder + offset)
            {
                _sortingGroup.sortingOrder = _targetCanvas.sortingOrder + offset;
            }

            if (_targetRenderer != null && _sortingGroup.sortingOrder != _targetRenderer.sortingOrder + offset)
            {
                _sortingGroup.sortingOrder = _targetRenderer.sortingOrder + offset;
            }
        }

        if (_canvas != null)
        {
            if (_targetCanvas != null && _canvas.sortingOrder != _targetCanvas.sortingOrder + offset)
            {
                _canvas.sortingOrder = _targetCanvas.sortingOrder + offset;
            }

            if (_targetRenderer != null && _canvas.sortingOrder != _targetRenderer.sortingOrder + offset)
            {
                _canvas.sortingOrder = _targetRenderer.sortingOrder + offset;
            }
        }
    }
}
