using System;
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
    /// <summary>
    /// 参考目标渲染方式
    /// </summary>
    public RenderSortType targetRenderType = RenderSortType.Canvas;

    public GameObject target;

    private Renderer targetRenderer;
    private Canvas targetCanvas;

    public int offset;

    private SortingGroup m_sortingGroup;
    private Canvas m_canvas;
    //        private Renderer own;

    void Start()
    {
        try
        {
            if (targetRenderType == RenderSortType.Spine || targetRenderType == RenderSortType.Renderer)
            {
                targetRenderer = target.GetComponent<Renderer>();
            }
            else
            {
                targetCanvas = target.GetComponentInParent<Canvas>();
            }
            m_canvas = this.gameObject.GetComponent<Canvas>();
            m_sortingGroup = this.gameObject.GetComponent<SortingGroup>();
        }
        catch (Exception e)
        {
            Debug.LogError(this.gameObject.name);
            Console.WriteLine(e);
            throw;
        }

    }


    void Update()
    {
        if (m_sortingGroup)
        {
            if (targetCanvas != null && m_sortingGroup.sortingOrder != targetCanvas.sortingOrder + offset)
            {
                m_sortingGroup.sortingOrder = targetCanvas.sortingOrder + offset;
            }

            if (targetRenderer != null && m_sortingGroup.sortingOrder != targetRenderer.sortingOrder + offset)
            {
                m_sortingGroup.sortingOrder = targetRenderer.sortingOrder + offset;
            }
        }
        if (m_canvas)
        {
            if (targetCanvas != null && m_canvas.sortingOrder != targetCanvas.sortingOrder + offset)
            {
                m_canvas.sortingOrder = targetCanvas.sortingOrder + offset;
            }
            if (targetRenderer != null && m_canvas.sortingOrder != targetRenderer.sortingOrder + offset)
            {
                m_canvas.sortingOrder = targetRenderer.sortingOrder + offset;
            }
        }

    }
}